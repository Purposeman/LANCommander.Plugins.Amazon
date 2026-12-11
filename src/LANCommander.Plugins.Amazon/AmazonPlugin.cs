using System.Reflection;
using LANCommander.Amazon.Api;
using LANCommander.Amazon.Auth;
using LANCommander.Amazon.Download;
using LANCommander.Plugins.Amazon.Api;
using LANCommander.Plugins.Amazon.Jobs;
using LANCommander.Plugins.Amazon.Storage;
using LANCommander.SDK.Plugins;
using LANCommander.Server.Plugins;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

[assembly: LANCommanderPlugin(
    typeof(LANCommander.Plugins.Amazon.AmazonPlugin),
    Id = LANCommander.Plugins.Amazon.AmazonPlugin.PluginId,
    // Built against 2.2.1, the version the server is held at.
    MinHostVersion = "2.2.0",
    Hosts = PluginHost.Server)]

namespace LANCommander.Plugins.Amazon;

/// <summary>Links Amazon Games accounts to the server and imports the games they own.</summary>
public sealed class AmazonPlugin : IPlugin
{
    public const string PluginId = "purposeman.amazon";

    public string Id => PluginId;
    public string Name => "Amazon Games";
    public string Version => typeof(AmazonPlugin).Assembly.GetName().Version?.ToString(3) ?? "0.0.0";
    public string Author => "Purposeman";

    public void ConfigureServices(IServiceCollection services)
    {
        services.AddSingleton<IServerRouteAssemblyExtension>(new AmazonRouteAssembly());
        services.AddSingleton<IServerNavigationExtension, AmazonNavigation>();

        // IPackageImporter, IStorageLocationProvider and IRedistributableProvider come from the server
        AddAmazonServices(services, _ => AmazonPluginPaths.ForHost());

        services.AddHostedService<AmazonImportWorker>();
    }

    public Task InitializeAsync(PluginContext context, CancellationToken cancellationToken)
    {
        // Reading the history now settles imports a restart cut short before anyone looks.
        var jobs = context.Services.GetRequiredService<AmazonImportJobService>();

        context.Logger.LogInformation(
            "Amazon Games plugin keeps its state in {Root}; {Count} import(s) in history",
            context.Services.GetRequiredService<AmazonPluginPaths>().Root,
            jobs.Jobs.Count);

        return Task.CompletedTask;
    }

    /// <summary>
    /// Registers everything the plugin needs that doesn't come from the host, so the tests can build
    /// the same container around a scratch directory.
    /// </summary>
    internal static void AddAmazonServices(IServiceCollection services, Func<IServiceProvider, AmazonPluginPaths> paths)
    {
        services.AddSingleton(paths);
        services.AddSingleton<AmazonSettingsStore>();
        services.AddSingleton(provider => new AmazonAccountStore(provider.GetRequiredService<AmazonPluginPaths>()));
        services.AddSingleton<AmazonImportMapStore>();
        services.AddSingleton<AmazonImportJobService>(provider => new AmazonImportJobService(
            provider.GetRequiredService<AmazonPluginPaths>(),
            provider.GetRequiredService<ILogger<AmazonImportJobService>>()));
        services.AddSingleton<AmazonLibraryCache>(_ => new AmazonLibraryCache());
        services.AddSingleton<AmazonPendingLogins>(_ => new AmazonPendingLogins());

        // The library sets the User-Agent the Amazon Games app sends on each request.
        services.AddHttpClient<AmazonAuthClient>(http => new AmazonAuthClient(http));
        services.AddHttpClient<AmazonDistributionClient>();
        services.AddHttpClient<AmazonDownloader>(client => client.Timeout = TimeSpan.FromMinutes(30));

        services.AddTransient<AmazonSessionManager>();
        services.AddTransient<AmazonLibraryService>();
        services.AddTransient<AmazonAccountLinker>();
        services.AddScoped<IAmazonImportExecutor, AmazonImportExecutor>();
    }

    private sealed class AmazonRouteAssembly : IServerRouteAssemblyExtension
    {
        public Assembly Assembly => typeof(AmazonPlugin).Assembly;
    }

    private sealed class AmazonNavigation : IServerNavigationExtension
    {
        public string Id => $"{PluginId}.library";
        public string Label => "Amazon Games";
        public string Href => AmazonRoutes.Library;
        public string? Icon => "Storefront";
        public int Order => 101;
    }
}

/// <summary>The plugin's pages.</summary>
public static class AmazonRoutes
{
    public const string Library = "/Plugins/Amazon";
    public const string Imports = "/Plugins/Amazon/Imports";
    public const string Accounts = "/Plugins/Amazon/Accounts";
    public const string Settings = "/Plugins/Amazon/Settings";
}
