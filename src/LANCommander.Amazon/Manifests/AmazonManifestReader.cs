using System.Buffers.Binary;
using System.Security.Cryptography;
using Google.Protobuf;
using LANCommander.Amazon.Paths;
using SharpCompress.Compressors.Xz;
using Proto = LANCommander.Amazon.Manifests.Proto;

namespace LANCommander.Amazon.Manifests;

/// <summary>
/// Reads <c>manifest.proto</c> as the download service serves it:
/// <c>[uint32 big-endian header length][ManifestHeader][body]</c>. The body is xz-compressed when
/// the header says lzma. The header's SHA-256 and RSA signature both cover the decompressed body.
/// </summary>
public static class AmazonManifestReader
{
    // Amazon's manifest signing key (from nile, nile/models/manifest.py).
    private const string AmazonPublicKey = """
        -----BEGIN PUBLIC KEY-----
        MIIBIjANBgkqhkiG9w0BAQEFAAOCAQ8AMIIBCgKCAQEA6fSRMUi3VpTtv9P4+KvM
        AcAIP4SYbTQfB1ns7vyUjsj8nrF2lGNtQTtGLnrNmM2ElZ2R7VmQtNiRtPMxToIW
        Rajin0H0OyzGrHA8P6w96Mj4q1JeORCzJeVFgLOBClCCMmB+5bJBWnJcq/sEMwu9
        gGynCeiYNLt7ZMVpL1GOsNjl+yLk7OMMGpMj1JWCVFfgYE9Lud1QZJllFAWhRBoT
        wTctAUZTikObFUoBm+KEiCsKIcay4WOybvJwxTNBUl2GL8c+ihrT2ntLPpb9aIJE
        /gXU3Ihl5oXe/0P/QN0CRu/ybXWLiGzIYqKIok4nepkdo8V3gWR55K801pOuck0B
        awIDAQAB
        -----END PUBLIC KEY-----
        """;

    /// <summary>Reads a manifest and checks its hash and signature.</summary>
    /// <param name="content">The bytes of <c>manifest.proto</c>.</param>
    /// <param name="verifySignature">Check Amazon's RSA signature. Only tests turn this off.</param>
    /// <exception cref="ManifestFormatException">The manifest is damaged or not signed by Amazon.</exception>
    public static AmazonManifest Read(ReadOnlySpan<byte> content, bool verifySignature = true)
    {
        if (content.Length < 4)
            throw new ManifestFormatException("The manifest is shorter than its header length.");

        var headerLength = BinaryPrimitives.ReadUInt32BigEndian(content);

        if (headerLength > content.Length - 4)
            throw new ManifestFormatException($"The manifest header says {headerLength} bytes, but only {content.Length - 4} follow.");

        Proto.ManifestHeader header;

        try
        {
            header = Proto.ManifestHeader.Parser.ParseFrom(content.Slice(4, (int)headerLength));
        }
        catch (InvalidProtocolBufferException ex)
        {
            throw new ManifestFormatException("The manifest header could not be read.", ex);
        }

        var body = Decompress(header, content[(4 + (int)headerLength)..]);

        CheckHash(header, body);

        if (verifySignature)
            CheckSignature(header, body);

        Proto.Manifest manifest;

        try
        {
            manifest = Proto.Manifest.Parser.ParseFrom(body);
        }
        catch (InvalidProtocolBufferException ex)
        {
            throw new ManifestFormatException("The manifest body could not be read.", ex);
        }

        return Map(manifest);
    }

    /// <inheritdoc cref="Read(ReadOnlySpan{byte}, bool)"/>
    public static async Task<AmazonManifest> ReadAsync(Stream stream, CancellationToken cancellationToken = default)
    {
        using var buffer = new MemoryStream();
        await stream.CopyToAsync(buffer, cancellationToken);

        return Read(buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
    }

    private static byte[] Decompress(Proto.ManifestHeader header, ReadOnlySpan<byte> body)
    {
        var algorithm = header.Compression?.Algorithm ?? Proto.CompressionAlgorithm.None;

        switch (algorithm)
        {
            case Proto.CompressionAlgorithm.None:
                return body.ToArray();

            case Proto.CompressionAlgorithm.Lzma:
                try
                {
                    using var input = new MemoryStream(body.ToArray(), writable: false);
                    using var xz = new XZStream(input);
                    using var output = new MemoryStream();
                    xz.CopyTo(output);
                    return output.ToArray();
                }
                catch (Exception ex) when (ex is not ManifestFormatException)
                {
                    throw new ManifestFormatException("The manifest body could not be decompressed.", ex);
                }

            default:
                throw new ManifestFormatException($"Unknown manifest compression: {algorithm}.");
        }
    }

    private static void CheckHash(Proto.ManifestHeader header, byte[] body)
    {
        if (header.Hash is null || !header.Hash.HasValue)
            return;

        if (header.Hash.Algorithm != Proto.HashAlgorithm.Sha256)
            throw new ManifestFormatException($"Unknown manifest hash: {header.Hash.Algorithm}.");

        if (!SHA256.HashData(body).AsSpan().SequenceEqual(header.Hash.Value.Span))
            throw new ManifestFormatException("The manifest's hash doesn't match its contents.");
    }

    private static void CheckSignature(Proto.ManifestHeader header, byte[] body)
    {
        if (header.Signature is null || !header.Signature.HasValue)
            throw new ManifestFormatException("The manifest is not signed.");

        if (header.Signature.Algorithm != Proto.SignatureAlgorithm.Sha256WithRsa)
            throw new ManifestFormatException($"Unknown manifest signature: {header.Signature.Algorithm}.");

        using var rsa = RSA.Create();
        rsa.ImportFromPem(AmazonPublicKey);

        if (!rsa.VerifyData(body, header.Signature.Value.Span, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1))
            throw new ManifestFormatException("The manifest is not signed by Amazon.");
    }

    private static AmazonManifest Map(Proto.Manifest manifest)
    {
        var files = new List<ManifestFile>();
        var directories = new List<string>();
        var packages = new List<string>();

        foreach (var package in manifest.Packages)
        {
            packages.Add(package.Name);

            foreach (var directory in package.Dirs)
            {
                var path = GamePath.Normalize(directory.Path);

                if (path.Length > 0)
                    directories.Add(path);
            }

            foreach (var file in package.Files)
            {
                if (file.Hash is null || file.Hash.Algorithm != Proto.HashAlgorithm.Sha256)
                    throw new ManifestFormatException($"{file.Path} has no SHA-256 hash ({file.Hash?.Algorithm}).");

                files.Add(new ManifestFile(
                    GamePath.Normalize(file.Path),
                    file.Size,
                    Convert.ToHexStringLower(file.Hash.Value.Span),
                    package.Name));
            }
        }

        return new AmazonManifest(files, directories, packages);
    }
}
