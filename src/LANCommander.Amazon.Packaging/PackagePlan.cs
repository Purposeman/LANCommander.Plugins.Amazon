using LANCommander.Amazon.Download;
using LANCommander.Amazon.Fuel;
using LANCommander.Amazon.Library;
using LANCommander.Amazon.Manifests;
using LANCommander.Amazon.Paths;
using LANCommander.SDK.Enums;

namespace LANCommander.Amazon.Packaging;

/// <summary>Everything known about a game before its files are fetched.</summary>
/// <param name="Game">The entitlement, for its title and metadata.</param>
/// <param name="VersionId">The version being packaged.</param>
/// <param name="Manifest">The download manifest.</param>
/// <param name="Fuel">The game's fuel.json.</param>
/// <param name="TextFiles">
/// Small game files already fetched, by normalized path – the batch files PostInstall runs, so they
/// can be looked into. Missing ones are treated as unknown.
/// </param>
/// <param name="MainExecutable">The bytes of the program fuel.json starts, if fetched, to tell a .NET one.</param>
public sealed record PackageInput(
    Entitlement Game,
    string VersionId,
    AmazonManifest Manifest,
    FuelConfig Fuel,
    IReadOnlyDictionary<string, string> TextFiles,
    byte[]? MainExecutable = null);

public sealed class PackageOptions
{
    /// <summary>
    /// A redistributable that installs the common runtimes on Windows (the Runtime Pack) is linked
    /// to the game. Then DirectX, Visual C++, .NET, PhysX, XNA and OpenAL aren't run on Windows,
    /// and their installers are left out of the archive where nothing else needs them.
    /// </summary>
    public bool RuntimePackLinked { get; init; } = true;

    /// <summary>
    /// The LANCommander game to write into, so that importing a game again (an update) replaces it
    /// instead of adding a second one. Null for a new game.
    /// </summary>
    public Guid? GameId { get; init; }

    /// <summary>
    /// How hard the game's files are compressed. Compression runs on one core and is what packaging
    /// waits on; much of a game (pak files, video, audio) is compressed already, so Fastest costs
    /// little space for a lot of time, and NoCompression leaves only the disk to wait on.
    /// </summary>
    public System.IO.Compression.CompressionLevel Compression { get; init; } = System.IO.Compression.CompressionLevel.Fastest;

    /// <summary>Recorded as the author of the package's records.</summary>
    public string Author { get; init; } = "LANCommander.Plugins.Amazon";

    /// <summary>
    /// The server platform the game is for, matched by name; the server adds one it lacks.
    /// LANCommander's metadata calls Windows <c>PC (Microsoft Windows)</c>.
    /// </summary>
    public string Platform { get; init; } = "Windows";

    /// <summary>The name the import report gets as a file at the root of the game's folder.</summary>
    public const string DefaultReportFileName = "Amazon-import.txt";

    /// <summary>
    /// The import report as a file at the root of the game's folder, under this name. Null leaves
    /// it out of the archive.
    /// </summary>
    public string? ReportFileName { get; init; } = DefaultReportFileName;

    /// <summary>
    /// The import report goes into the game's notes. When false, the notes are <see cref="Notes"/>.
    /// </summary>
    public bool ReportInNotes { get; init; }

    /// <summary>
    /// The game's notes when the report doesn't go there: on an update, the notes it already has,
    /// since importing writes every field of the game.
    /// </summary>
    public string? Notes { get; init; }
}

/// <summary>A script the package carries.</summary>
/// <param name="Type">When it runs.</param>
/// <param name="Platforms">Where it runs; None means everywhere.</param>
/// <param name="RequiresAdmin">Asks for administrator rights on Windows.</param>
/// <param name="Contents">The PowerShell.</param>
public sealed record PlannedScript(ScriptType Type, RuntimePlatform Platforms, bool RequiresAdmin, string Contents);

/// <summary>A file left out of the archive, and why.</summary>
public sealed record ExcludedFile(ManifestFile File, string Reason);

/// <summary>What goes into the package, decided before anything big is downloaded.</summary>
/// <param name="Files">Files to fetch and archive, with the path each gets in the archive.</param>
/// <param name="Excluded">Files left out.</param>
/// <param name="Main">How the game starts.</param>
/// <param name="Steps">The PostInstall steps, as recognised.</param>
/// <param name="Scripts">Scripts for the package.</param>
/// <param name="Warnings">Things worth a look, most important first.</param>
/// <param name="CaseConflicts">Folders merged because they differed only in letter case.</param>
/// <param name="Report">A plain-text account of what was done, for a file in the archive or the game's notes.</param>
public sealed record PackagePlan(
    IReadOnlyList<DownloadItem> Files,
    IReadOnlyList<ExcludedFile> Excluded,
    FuelCommand Main,
    IReadOnlyList<ClassifiedStep> Steps,
    IReadOnlyList<PlannedScript> Scripts,
    IReadOnlyList<string> Warnings,
    IReadOnlyList<CaseConflict> CaseConflicts,
    string Report)
{
    public long TotalSize => Files.Sum(item => item.File.Size);
    public long ExcludedSize => Excluded.Sum(item => item.File.Size);
}
