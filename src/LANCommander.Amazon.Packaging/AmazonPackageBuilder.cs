using LANCommander.Amazon.Download;
using Sdk = LANCommander.SDK.Models.Manifest;

namespace LANCommander.Amazon.Packaging;

/// <summary>A written package.</summary>
public sealed record PackageResult(string OutputPath, Sdk.Game Game, PackagePlan Plan);

/// <summary>Writes the package for a plan whose files are on disk.</summary>
public static class AmazonPackageBuilder
{
    /// <param name="input">The game.</param>
    /// <param name="plan">The plan from <see cref="PackagePlanner.Plan"/>.</param>
    /// <param name="filesDirectory">Where the plan's files are.</param>
    /// <param name="sourcePath">
    /// A file's path under <paramref name="filesDirectory"/>. Defaults to its target path, which is
    /// where <see cref="AmazonDownloader"/> puts it. A tree downloaded otherwise (nile) has files
    /// at their manifest paths.
    /// </param>
    public static async Task<PackageResult> BuildAsync(
        PackageInput input,
        PackagePlan plan,
        string filesDirectory,
        string outputPath,
        IEnumerable<RedistributableLink> redistributables,
        PackageOptions? options = null,
        Func<DownloadItem, string>? sourcePath = null,
        IProgress<PackagingProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        options ??= new PackageOptions();
        sourcePath ??= item => item.TargetPath;

        var root = Path.GetFullPath(filesDirectory);
        var files = new List<(string, string)>();

        foreach (var item in plan.Files)
        {
            var path = Path.Combine(root, sourcePath(item));

            if (!File.Exists(path))
                throw new FileNotFoundException($"{item.File.Path} is missing from {root}.", path);

            files.Add((path, item.TargetPath));
        }

        var game = GameManifestMapper.Map(input.Game, input.VersionId, plan, redistributables, options);

        if (options.GameId is { } id && id != Guid.Empty)
            game.Id = id;

        var textFiles = new List<(string, string)>();

        if (!string.IsNullOrWhiteSpace(options.ReportFileName))
            textFiles.Add((ReportEntryName(options.ReportFileName, plan), plan.Report.ReplaceLineEndings("\r\n")));

        await LcxWriter.WriteAsync(outputPath, game, files, plan.Scripts, options.Author, progress, cancellationToken, options.Compression, textFiles);

        return new PackageResult(outputPath, game, plan);
    }

    /// <summary>The report's name in the archive; one the game itself uses gets a suffix.</summary>
    internal static string ReportEntryName(string name, PackagePlan plan)
    {
        var taken = plan.Files.Select(item => item.TargetPath).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (!taken.Contains(name))
            return name;

        var stem = Path.GetFileNameWithoutExtension(name);
        var extension = Path.GetExtension(name);

        for (var n = 2; ; n++)
        {
            var candidate = $"{stem} ({n}){extension}";

            if (!taken.Contains(candidate))
                return candidate;
        }
    }
}
