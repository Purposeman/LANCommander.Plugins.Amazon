using System.IO.Compression;
using LANCommander.Amazon.Download;
using LANCommander.SDK.Helpers;
using Sdk = LANCommander.SDK.Models.Manifest;

namespace LANCommander.Amazon.Packaging;

/// <summary>How far writing the package has come.</summary>
public sealed record PackagingProgress(int FilesDone, int FilesTotal, long BytesDone, long BytesTotal);

/// <summary>
/// Writes an <c>.lcx</c> package. Layout as in LANCommander.Plugins.GOG's LcxWriterService (MIT,
/// Copyright (c) 2024 LANCommander), which follows the server's own LCXBuilder:
/// <code>
/// package.lcx
/// +- Manifest.yml          exact case
/// +- Archives/{Archive.Id} a ZIP, paths relative to the install root
/// +- Scripts/{Script.Id}   raw PowerShell, no extension
/// </code>
/// Unlike the GOG writer, it archives a given list of files under given names (so files left out
/// stay out and merged folders get one spelling), each script keeps its own platforms, the archive
/// entry is stored rather than deflated a second time, and the compression level is a choice.
/// </summary>
public static class LcxWriter
{
    /// <param name="outputPath">Where to write the <c>.lcx</c>.</param>
    /// <param name="game">The manifest; gains its archive and script records here.</param>
    /// <param name="files">Each file's path on disk and its name in the archive (with <c>/</c>).</param>
    /// <param name="scripts">The scripts to carry.</param>
    public static async Task WriteAsync(
        string outputPath,
        Sdk.Game game,
        IReadOnlyList<(string SourcePath, string EntryName)> files,
        IReadOnlyList<PlannedScript> scripts,
        string author,
        IProgress<PackagingProgress>? progress = null,
        CancellationToken cancellationToken = default,
        CompressionLevel compression = CompressionLevel.Fastest,
        IReadOnlyList<(string EntryName, string Contents)>? textFiles = null)
    {
        var now = DateTime.UtcNow;
        var archiveId = Guid.NewGuid();

        if (Path.GetDirectoryName(Path.GetFullPath(outputPath)) is { Length: > 0 } folder)
            Directory.CreateDirectory(folder);

        await using var output = File.Create(outputPath);
        using var package = new ZipArchive(output, ZipArchiveMode.Create);

        var uncompressed = await WriteArchiveAsync(package, archiveId, files, textFiles ?? [], compression, progress, cancellationToken);
        var compressed = output.Position;

        foreach (var script in scripts)
        {
            var id = Guid.NewGuid();
            var entry = package.CreateEntry($"Scripts/{id}", CompressionLevel.NoCompression);

            await using (var stream = entry.Open())
            await using (var writer = new StreamWriter(stream))
                await writer.WriteAsync(script.Contents);

            game.Scripts.Add(new Sdk.Script
            {
                Id = id,
                Type = script.Type,
                Name = script.Type.ToString(),
                RequiresAdmin = script.RequiresAdmin,
                Platforms = script.Platforms,
                CreatedOn = now,
                CreatedBy = author,
                UpdatedOn = now,
                UpdatedBy = author,
            });
        }

        game.Archives.Add(new Sdk.Archive
        {
            Id = archiveId,
            ObjectKey = archiveId.ToString(),
            Version = string.IsNullOrWhiteSpace(game.Version) ? "1.0" : game.Version,
            CompressedSize = compressed,
            UncompressedSize = uncompressed,
            CreatedOn = now,
            CreatedBy = author,
            UpdatedOn = now,
            UpdatedBy = author,
        });

        game.CreatedOn = now;
        game.CreatedBy = author;
        game.UpdatedOn = now;
        game.UpdatedBy = author;

        var manifestEntry = package.CreateEntry(ManifestHelper.ManifestFilename, CompressionLevel.NoCompression);

        await using (var stream = manifestEntry.Open())
        await using (var writer = new StreamWriter(stream))
            await writer.WriteAsync(ManifestHelper.Serialize(game));
    }

    private static async Task<long> WriteArchiveAsync(
        ZipArchive package,
        Guid archiveId,
        IReadOnlyList<(string SourcePath, string EntryName)> files,
        IReadOnlyList<(string EntryName, string Contents)> textFiles,
        CompressionLevel compression,
        IProgress<PackagingProgress>? progress,
        CancellationToken cancellationToken)
    {
        var total = files.Sum(file => new FileInfo(file.SourcePath).Length);
        long done = 0;

        // Stored: the archive inside is compressed already, and the server copies it out as it is.
        // (Deflating it a second time costs a core for nothing, here and again when importing.)
        var entry = package.CreateEntry($"Archives/{archiveId}", CompressionLevel.NoCompression);

        await using var entryStream = entry.Open();
        using var archive = new ZipArchive(entryStream, ZipArchiveMode.Create, leaveOpen: true);

        for (var index = 0; index < files.Count; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var (source, name) = files[index];
            var inner = archive.CreateEntry(name, compression);
            inner.LastWriteTime = File.GetLastWriteTime(source);

            await using (var target = inner.Open())
            await using (var input = File.OpenRead(source))
            {
                await input.CopyToAsync(target, cancellationToken);
                done += input.Length;
            }

            progress?.Report(new PackagingProgress(index + 1, files.Count, done, total));
        }

        // Files written here rather than taken from disk, such as the import report
        foreach (var (name, contents) in textFiles)
        {
            var bytes = System.Text.Encoding.UTF8.GetBytes(contents);
            var inner = archive.CreateEntry(name, compression);

            await using (var target = inner.Open())
                await target.WriteAsync(bytes, cancellationToken);

            done += bytes.Length;
        }

        return done;
    }
}
