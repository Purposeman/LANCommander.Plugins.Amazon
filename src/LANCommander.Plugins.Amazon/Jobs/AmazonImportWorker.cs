using LANCommander.Amazon.Api;
using LANCommander.Amazon.Manifests;
using LANCommander.Plugins.Amazon.Api;
using LANCommander.Plugins.Amazon.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace LANCommander.Plugins.Amazon.Jobs;

/// <summary>
/// Runs queued Amazon imports in the background. Nothing may escape <see cref="ExecuteAsync"/>:
/// the host stops itself when a background service faults, so a failed import is recorded against
/// the import and the worker carries on.
/// </summary>
public sealed class AmazonImportWorker(
    AmazonImportJobService jobs,
    AmazonSettingsStore settings,
    IServiceScopeFactory scopes,
    ILogger<AmazonImportWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        int concurrency;

        try
        {
            concurrency = Math.Clamp(settings.Current.MaxConcurrentImports, 1, 8);
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not read the Amazon plugin settings; running one import at a time");

            concurrency = 1;
        }

        jobs.Concurrency = concurrency;

        await Task.WhenAll(Enumerable.Range(0, concurrency).Select(_ => ConsumeAsync(stoppingToken)));
    }

    private async Task ConsumeAsync(CancellationToken stoppingToken)
    {
        try
        {
            await foreach (var id in jobs.Queue.ReadAllAsync(stoppingToken))
                await RunAsync(id, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    internal async Task RunAsync(Guid id, CancellationToken stoppingToken)
    {
        if (jobs.TryStart(id, stoppingToken) is not { } claimed)
            return;

        var (job, token) = claimed;

        logger.LogInformation("Importing {Title} ({ProductId}) from Amazon Games", job.Title, job.ProductId);

        try
        {
            await using var scope = scopes.CreateAsyncScope();

            var executor = scope.ServiceProvider.GetRequiredService<IAmazonImportExecutor>();
            var outcome = await executor.ExecuteAsync(job, jobs.ReporterFor(id), token);

            jobs.Complete(id, outcome);

            logger.LogInformation("Imported {Title} from Amazon Games as game {GameId}", job.Title, outcome.GameId);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (stoppingToken.IsCancellationRequested)
            {
                jobs.Fail(id, "The server stopped before this import finished.");
            }
            else
            {
                jobs.MarkCancelled(id);

                logger.LogInformation("Import of {Title} from Amazon Games was cancelled", job.Title);
            }
        }
        catch (Exception exception)
        {
            logger.LogError(exception, "Importing {Title} ({ProductId}) from Amazon Games failed", job.Title, job.ProductId);

            jobs.Fail(id, Describe(exception));
        }
    }

    /// <summary>Says why an import failed, in terms an administrator can act on.</summary>
    internal static string Describe(Exception exception) => exception switch
    {
        AmazonImportException or AmazonSignInException => exception.Message,
        AmazonApiException { IsUnauthorized: true } => "Amazon no longer accepts this account's sign-in. Link it again on the Accounts page.",
        AmazonApiException api => api.Message,
        ManifestFormatException manifest => $"The download manifest is damaged or not signed by Amazon: {manifest.Message}",
        InvalidDataException damaged => $"A file kept arriving damaged: {damaged.Message}",
        HttpRequestException http => $"Amazon could not be reached: {http.Message}",
        FormatException format => $"The game's fuel.json could not be read: {format.Message}",
        IOException io => $"Could not write the game files: {io.Message}",
        UnauthorizedAccessException access => $"Could not write the game files: {access.Message}",
        _ => exception.Message,
    };
}
