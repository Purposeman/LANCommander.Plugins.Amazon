namespace LANCommander.Amazon.Manifests;

/// <summary>A file of a game, as the download manifest lists it.</summary>
/// <param name="Path">Path inside the game, normalized to <c>/</c>, Amazon's own letter case.</param>
/// <param name="Size">Size in bytes.</param>
/// <param name="Sha256">SHA-256 of the file, lower-case hex. The CDN serves the file at <c>files/{Sha256}</c>.</param>
/// <param name="Package">The manifest package the file is in (so far always <c>required</c>).</param>
public sealed record ManifestFile(string Path, long Size, string Sha256, string Package);

/// <summary>A game's download manifest: every file, with its size and hash.</summary>
/// <param name="Files">Every file, in manifest order.</param>
/// <param name="Directories">Folders the manifest lists on their own, normalized (may be empty folders).</param>
/// <param name="Packages">Names of the manifest's packages, in order.</param>
public sealed record AmazonManifest(
    IReadOnlyList<ManifestFile> Files,
    IReadOnlyList<string> Directories,
    IReadOnlyList<string> Packages)
{
    /// <summary>Total size of every file, in bytes.</summary>
    public long TotalSize => Files.Sum(file => file.Size);
}

/// <summary>The manifest could not be read, or its hash or signature is wrong.</summary>
public sealed class ManifestFormatException(string message, Exception? inner = null)
    : Exception(message, inner);
