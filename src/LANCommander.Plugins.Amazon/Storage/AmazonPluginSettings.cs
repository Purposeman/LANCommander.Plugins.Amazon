namespace LANCommander.Plugins.Amazon.Storage;

/// <summary>Settings an administrator can change from the plugin's settings page.</summary>
public sealed record AmazonPluginSettings
{
    /// <summary>
    /// Scratch space for downloads and packages. Each import needs room for the game's files and
    /// the package at once. Empty means the default.
    /// </summary>
    public string? WorkDirectory { get; init; }

    /// <summary>How many imports run at once. Takes effect when the server restarts.</summary>
    public int MaxConcurrentImports { get; init; } = 1;

    /// <summary>Files downloaded at the same time within one import.</summary>
    public int DownloadParallelism { get; init; } = 6;

    /// <summary>
    /// How hard games are compressed when packaged: Fastest (default, zlib level 1), Optimal
    /// (zlib level 6, smaller and several times slower) or NoCompression (largest, as fast as the disk).
    /// </summary>
    public System.IO.Compression.CompressionLevel Compression { get; init; } = System.IO.Compression.CompressionLevel.Fastest;

    /// <summary>The platform imported games are for, matched by name on the server.</summary>
    public string Platform { get; init; } = DefaultPlatform;

    /// <summary>What LANCommander's metadata calls Windows.</summary>
    public const string DefaultPlatform = "PC (Microsoft Windows)";

    /// <summary>Where the import report goes: a file in the game's folder (default), the game's notes, or both.</summary>
    public AmazonReportLocation ReportLocation { get; init; } = AmazonReportLocation.File;

    /// <summary>Archive storage location offered first when queueing an import.</summary>
    public Guid? DefaultStorageLocationId { get; init; }

    /// <summary>Leave each import's downloaded files in the work directory afterwards, for troubleshooting.</summary>
    public bool KeepWorkFiles { get; init; }

    /// <summary>
    /// The redistributable that installs the common runtimes on Windows (DirectX, Visual C++, .NET,
    /// OpenAL, PhysX, XNA). Linked to every imported game; when set, games' own copies of those
    /// installers are left out of their packages.
    /// </summary>
    public Guid? RuntimePackId { get; init; }

    /// <summary>Other redistributables every imported game is linked to (umu-launcher, for one).</summary>
    public IReadOnlyList<Guid> Redistributables { get; init; } = [];
}

/// <summary>Where an import's report goes.</summary>
public enum AmazonReportLocation
{
    /// <summary>A text file at the root of the game's folder; the game's notes are left as they are.</summary>
    File,

    /// <summary>The game's notes.</summary>
    Notes,

    /// <summary>Both.</summary>
    Both,
}
