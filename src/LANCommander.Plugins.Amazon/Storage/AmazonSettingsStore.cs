namespace LANCommander.Plugins.Amazon.Storage;

/// <summary>Holds the plugin's settings and persists them.</summary>
public sealed class AmazonSettingsStore(AmazonPluginPaths paths)
{
    private readonly Lock _lock = new();
    private AmazonPluginSettings? _settings;

    public AmazonPluginSettings Current
    {
        get
        {
            lock (_lock)
                return _settings ??= JsonFile.Read(paths.Settings, AmazonJsonContext.Default.AmazonPluginSettings)
                                     ?? new AmazonPluginSettings();
        }
    }

    /// <summary>The scratch directory imports should use.</summary>
    public string WorkDirectory
        => string.IsNullOrWhiteSpace(Current.WorkDirectory) ? paths.DefaultWork : Current.WorkDirectory;

    public void Save(AmazonPluginSettings settings)
    {
        var normalized = settings with
        {
            MaxConcurrentImports = Math.Clamp(settings.MaxConcurrentImports, 1, 8),
            DownloadParallelism = Math.Clamp(settings.DownloadParallelism, 1, 16),
            WorkDirectory = string.IsNullOrWhiteSpace(settings.WorkDirectory) ? null : settings.WorkDirectory.Trim(),
            RuntimePackId = settings.RuntimePackId == Guid.Empty ? null : settings.RuntimePackId,
            Compression = Enum.IsDefined(settings.Compression) && settings.Compression != System.IO.Compression.CompressionLevel.SmallestSize
                ? settings.Compression
                : System.IO.Compression.CompressionLevel.Fastest,
            Platform = string.IsNullOrWhiteSpace(settings.Platform) ? AmazonPluginSettings.DefaultPlatform : settings.Platform.Trim(),
            ReportLocation = Enum.IsDefined(settings.ReportLocation) ? settings.ReportLocation : AmazonReportLocation.File,
            Redistributables = (settings.Redistributables ?? [])
                .Where(id => id != Guid.Empty && id != settings.RuntimePackId)
                .Distinct()
                .ToList(),
        };

        lock (_lock)
        {
            JsonFile.Write(paths.Settings, normalized, AmazonJsonContext.Default.AmazonPluginSettings);

            _settings = normalized;
        }
    }
}
