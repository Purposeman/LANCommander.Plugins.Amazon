using LANCommander.Amazon.Api;
using LANCommander.Amazon.Download;
using LANCommander.Amazon.Fuel;
using LANCommander.Amazon.Library;
using LANCommander.Amazon.Packaging;
using LANCommander.Plugins.Amazon.Api;
using LANCommander.Plugins.Amazon.Storage;
using LANCommander.SDK.Enums;
using LANCommander.Server.Plugins;
using Microsoft.Extensions.Logging;

namespace LANCommander.Plugins.Amazon.Jobs;

/// <summary>Runs one import from start to finish.</summary>
public interface IAmazonImportExecutor
{
    Task<AmazonImportOutcome> ExecuteAsync(AmazonImportJobSnapshot job, IAmazonImportReporter reporter, CancellationToken cancellationToken);
}

/// <summary>
/// Imports a game from Amazon: asks for the current download, reads its manifest and fuel.json,
/// decides what the package holds, downloads only those files (each checked against its SHA-256),
/// writes the package and hands it to the server.
/// </summary>
/// <remarks>
/// Each import works in its own folder under the work directory, named after the product, so a
/// failed or cancelled import that is retried picks up the files it already has. The folder goes
/// once the import succeeds, unless the settings keep work files.
/// </remarks>
public sealed class AmazonImportExecutor(
    AmazonDistributionClient api,
    AmazonDownloader downloader,
    AmazonSessionManager sessions,
    AmazonLibraryCache library,
    AmazonSettingsStore settings,
    AmazonImportMapStore imports,
    IPackageImporter importer,
    IRedistributableProvider redistributables,
    IGameProvider games,
    ILogger<AmazonImportExecutor> logger) : IAmazonImportExecutor
{
    public const string Author = "LANCommander.Plugins.Amazon";

    public async Task<AmazonImportOutcome> ExecuteAsync(
        AmazonImportJobSnapshot job,
        IAmazonImportReporter reporter,
        CancellationToken cancellationToken)
    {
        var options = settings.Current;
        var work = Path.Combine(settings.WorkDirectory, SafeName(job.ProductId));
        var early = Path.Combine(work, "early");
        var files = Path.Combine(work, "game");
        var package = Path.Combine(work, "package.lcx");
        var succeeded = false;

        try
        {
            // Resolve: where the current version is, and what it holds.
            var download = await sessions.CallAsync(job.AccountId, c => api.GetGameDownloadAsync(c, job.EntitlementId, cancellationToken), cancellationToken);

            reporter.Version(download.VersionId);
            reporter.Progress(0, 0, "Reading the manifest");

            var manifest = await api.GetManifestAsync(download, cancellationToken);
            var fuelFile = manifest.Files.FirstOrDefault(file => file.Path.Equals(FuelReader.FileName, StringComparison.OrdinalIgnoreCase))
                           ?? throw new AmazonImportException("The game has no fuel.json, so there is no telling how it starts.");

            // The planner needs fuel.json, the batch files PostInstall runs, and the program the
            // game starts (to tell a .NET one). They are small; fetch them first.
            await downloader.DownloadAsync(download, [new DownloadItem(fuelFile, fuelFile.Path)], early, cancellationToken: cancellationToken);
            var fuel = FuelReader.Parse(await File.ReadAllTextAsync(Path.Combine(early, fuelFile.Path), cancellationToken));

            var input = new PackageInput(Entitlement(job), download.VersionId, manifest, fuel, new Dictionary<string, string>());
            var batches = PackagePlanner.FilesToRead(input);
            var mainExecutable = PackagePlanner.MainExecutableToRead(input);
            var earlyFiles = batches.Concat(mainExecutable is null ? [] : [mainExecutable]).DistinctBy(file => file.Path).ToList();

            if (earlyFiles.Count > 0)
                await downloader.DownloadAsync(download, earlyFiles.Select(file => new DownloadItem(file, file.Path)).ToList(), early, cancellationToken: cancellationToken);

            input = input with
            {
                TextFiles = batches.ToDictionary(file => file.Path, file => File.ReadAllText(Path.Combine(early, file.Path))),
                MainExecutable = mainExecutable is null ? null : await File.ReadAllBytesAsync(Path.Combine(early, mainExecutable.Path), cancellationToken),
            };

            var (runtimePack, links) = await RedistributablesAsync(options, reporter, cancellationToken);
            var previous = imports.Get(job.ProductId);

            var packageOptions = new PackageOptions
            {
                RuntimePackLinked = runtimePack,
                GameId = previous?.GameId,
                Author = Author,
                Compression = options.Compression,
                Platform = options.Platform,
                ReportFileName = options.ReportLocation == AmazonReportLocation.Notes ? null : PackageOptions.DefaultReportFileName,
                ReportInNotes = options.ReportLocation != AmazonReportLocation.File,
                Notes = options.ReportLocation == AmazonReportLocation.File ? await ExistingNotesAsync(previous?.GameId, cancellationToken) : null,
            };

            var plan = PackagePlanner.Plan(input, packageOptions);

            foreach (var warning in plan.Warnings)
                reporter.Warning(warning);

            // Download only what the package holds.
            reporter.Stage(AmazonImportStage.Downloading, $"{plan.Files.Count:N0} files");

            await downloader.DownloadAsync(
                download,
                plan.Files,
                files,
                new DownloadOptions { Parallelism = options.DownloadParallelism },
                new SynchronousProgress<DownloadProgress>(progress =>
                    reporter.Progress(progress.BytesDone, progress.BytesTotal, $"{progress.FilesDone:N0} of {progress.FilesTotal:N0} files")),
                cancellationToken);

            // Package
            reporter.Stage(AmazonImportStage.Packaging, "Building package");

            var result = await AmazonPackageBuilder.BuildAsync(
                input, plan, files, package, links, packageOptions,
                progress: new SynchronousProgress<PackagingProgress>(progress =>
                    reporter.Progress(progress.BytesDone, progress.BytesTotal, $"{progress.FilesDone:N0} of {progress.FilesTotal:N0} files")),
                cancellationToken: cancellationToken);

            // The files are in the package now; free the space before the server copies it.
            if (!options.KeepWorkFiles)
                DeleteDirectory(files);

            // Import
            reporter.Stage(AmazonImportStage.Importing, "Importing into LANCommander");

            var gameId = (await importer.ImportFileAsync(package, job.StorageLocationId, ManifestType.Game, cancellationToken)).RecordId;

            imports.Record(new AmazonImportRecord
            {
                ProductId = job.ProductId,
                GameId = gameId,
                Title = result.Game.Title,
                Version = download.VersionId,
                ImportedOn = DateTimeOffset.UtcNow,
            });

            succeeded = true;

            return new AmazonImportOutcome(gameId, download.VersionId, plan.Warnings);
        }
        finally
        {
            // A failed import keeps its downloaded files, so a retry resumes; a finished one tidies up.
            if (!options.KeepWorkFiles)
            {
                try
                {
                    if (succeeded)
                        DeleteDirectory(work);
                    else if (File.Exists(package))
                        File.Delete(package);
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
                {
                    logger.LogWarning("Could not clean up {Directory}: {Message}", work, exception.Message);
                }
            }
        }
    }

    /// <summary>The game from the library, for its metadata; a bare one if the library isn't read.</summary>
    private Entitlement Entitlement(AmazonImportJobSnapshot job) =>
        library.Find(job.ProductId)?.Entitlement
        ?? new Entitlement { Id = job.EntitlementId, Product = new Product { Id = job.ProductId, Title = job.Title } };

    /// <summary>
    /// The Runtime Pack and the other redistributables the settings ask for, dropping any removed
    /// from the server since they were chosen.
    /// </summary>
    private async Task<(bool RuntimePack, IReadOnlyList<RedistributableLink> Links)> RedistributablesAsync(
        AmazonPluginSettings options, IAmazonImportReporter reporter, CancellationToken cancellationToken)
    {
        var wanted = options.Redistributables.ToList();

        if (options.RuntimePackId is { } pack)
            wanted.Insert(0, pack);

        if (wanted.Count == 0)
            return (false, []);

        var available = await redistributables.GetAsync(cancellationToken);
        var links = available
            .Where(redistributable => wanted.Contains(redistributable.Id))
            .Select(redistributable => new RedistributableLink(redistributable.Id, redistributable.Name))
            .ToList();

        var runtimePack = options.RuntimePackId is { } id && links.Any(link => link.Id == id);

        if (options.RuntimePackId is not null && !runtimePack)
            reporter.Warning("The Runtime Pack chosen in the settings is no longer on the server, so the game's own runtime installers were kept.");

        var missing = wanted.Count - links.Count - (options.RuntimePackId is not null && !runtimePack ? 1 : 0);

        if (missing > 0)
            reporter.Warning(missing == 1
                ? "1 redistributable chosen in the settings is no longer on the server and was not linked."
                : $"{missing} redistributables chosen in the settings are no longer on the server and were not linked.");

        return (runtimePack, links);
    }

    /// <summary>
    /// The notes of the game an update replaces. Importing writes every field of the game, so
    /// without them an update would empty the notes when the report goes to a file instead.
    /// </summary>
    private async Task<string?> ExistingNotesAsync(Guid? gameId, CancellationToken cancellationToken)
    {
        if (gameId is not { } id || id == Guid.Empty)
            return null;

        try
        {
            return (await games.GetAsync(id, cancellationToken))?.Notes;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Could not read the notes of game {GameId}; the update leaves them empty", id);
            return null;
        }
    }

    private static string SafeName(string productId) =>
        string.Concat(productId.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == ':' ? '_' : c));

    private static void DeleteDirectory(string path)
    {
        if (Directory.Exists(path))
            Directory.Delete(path, recursive: true);
    }
}

/// <summary>Reports on the calling thread, in order.</summary>
internal sealed class SynchronousProgress<T>(Action<T> report) : IProgress<T>
{
    public void Report(T value) => report(value);
}
