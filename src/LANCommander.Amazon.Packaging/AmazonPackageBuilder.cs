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

        var game = GameManifestMapper.Map(input.Game, input.VersionId, plan, redistributables);

        if (options.GameId is { } id && id != Guid.Empty)
            game.Id = id;

        await LcxWriter.WriteAsync(outputPath, game, files, plan.Scripts, options.Author, progress, cancellationToken, options.Compression);

        return new PackageResult(outputPath, game, plan);
    }
}
