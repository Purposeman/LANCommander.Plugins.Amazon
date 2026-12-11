namespace LANCommander.Amazon.Fuel;

/// <summary>A game's <c>fuel.json</c>: how it starts and what runs after it is installed.</summary>
/// <param name="SchemaVersion">"2" in every file seen so far.</param>
/// <param name="Main">How the game starts, or null if the file has no <c>Main</c>.</param>
/// <param name="PostInstall">Programs to run once after installing, in order.</param>
/// <param name="Registry">Registry values to write after installing.</param>
/// <param name="UnknownFields">Top-level fields this reader doesn't understand, for a warning.</param>
public sealed record FuelConfig(
    string? SchemaVersion,
    FuelCommand? Main,
    IReadOnlyList<FuelPostInstall> PostInstall,
    IReadOnlyList<FuelRegistryEntry> Registry,
    IReadOnlyList<string> UnknownFields);

/// <summary>The program that starts the game.</summary>
/// <param name="Command">Path inside the game, normalized to <c>/</c>.</param>
/// <param name="Args">Arguments, one per entry.</param>
/// <param name="WorkingSubdirOverride">Folder to start in, normalized, or null for the game root.</param>
public sealed record FuelCommand(string Command, IReadOnlyList<string> Args, string? WorkingSubdirOverride);

/// <summary>A program run after installing.</summary>
/// <param name="Command">Path inside the game, normalized to <c>/</c>.</param>
/// <param name="Args">Arguments, one per entry.</param>
/// <param name="ValidReturns">Exit codes that mean success; empty means only 0.</param>
/// <param name="AlwaysRun">Run again on every install/update, not just the first.</param>
public sealed record FuelPostInstall(
    string Command,
    IReadOnlyList<string> Args,
    IReadOnlyList<int> ValidReturns,
    bool AlwaysRun);

/// <summary>Registry values written after installing, all under one key.</summary>
/// <param name="Key">Full key, with the hive spelled out (<c>HKEY_CURRENT_USER\SOFTWARE\…</c>).</param>
/// <param name="Values">Value name → value as written in fuel.json. May contain <c>%game.installpath%</c>.</param>
/// <param name="Type">Value type: <c>STRING</c> or <c>DWORD</c> so far.</param>
/// <param name="Operation"><c>WRITE</c> so far.</param>
public sealed record FuelRegistryEntry(
    string Key,
    IReadOnlyDictionary<string, string> Values,
    string Type,
    string Operation);
