using System.Text.RegularExpressions;
using LANCommander.Amazon.Fuel;

namespace LANCommander.Amazon.Packaging;

/// <summary>What a PostInstall step installs.</summary>
public enum DependencyKind
{
    /// <summary>Not recognised: run as it is, on both platforms, and flagged for a look.</summary>
    Unknown,
    DirectX,
    VisualCpp,
    OpenAL,
    DotNet,
    PhysX,
    Xna,

    /// <summary>
    /// A batch file that only installs a Windows compatibility database (<c>sdbinst</c>). Wine has
    /// no use for it; on Windows it needs administrator rights.
    /// </summary>
    CompatibilityDatabase,
}

/// <summary>A PostInstall step and what it was recognised as.</summary>
/// <param name="Step">The step as fuel.json gives it.</param>
/// <param name="Kind">What it installs.</param>
public sealed record ClassifiedStep(FuelPostInstall Step, DependencyKind Kind)
{
    /// <summary>
    /// Installed system-wide on Windows (so the Runtime Pack covers it) and built into Proton on
    /// Linux (so it is never needed there).
    /// </summary>
    public bool IsCommonRuntime => Kind is DependencyKind.DirectX or DependencyKind.VisualCpp
        or DependencyKind.DotNet or DependencyKind.PhysX or DependencyKind.Xna;
}

/// <summary>Recognises the redistributables that games' PostInstall steps run.</summary>
public static partial class DependencyClassifier
{
    /// <param name="step">The step.</param>
    /// <param name="readText">
    /// Reads a game file's text by its normalized path, or null if it isn't available. Used to look
    /// inside batch files.
    /// </param>
    public static ClassifiedStep Classify(FuelPostInstall step, Func<string, string?> readText)
    {
        var name = Path.GetFileName(step.Command);

        var kind = name switch
        {
            _ when DirectXPattern().IsMatch(name) => DependencyKind.DirectX,
            _ when VisualCppPattern().IsMatch(name) => DependencyKind.VisualCpp,
            _ when OpenALPattern().IsMatch(name) => DependencyKind.OpenAL,
            _ when DotNetPattern().IsMatch(name) => DependencyKind.DotNet,
            _ when PhysXPattern().IsMatch(name) => DependencyKind.PhysX,
            _ when XnaPattern().IsMatch(name) => DependencyKind.Xna,
            _ when BatchPattern().IsMatch(name) && IsCompatibilityDatabaseOnly(readText(step.Command)) => DependencyKind.CompatibilityDatabase,
            _ => DependencyKind.Unknown,
        };

        return new ClassifiedStep(step, kind);
    }

    /// <summary>
    /// True when a batch file does nothing but install compatibility databases: every line is
    /// <c>sdbinst</c>, or harmless (<c>@echo off</c>, <c>echo</c>, comments, <c>sleep</c>/<c>timeout</c>,
    /// <c>exit</c>, <c>cls</c>, <c>pause</c>, labels, <c>cd</c>/<c>pushd</c>/<c>popd</c>).
    /// </summary>
    internal static bool IsCompatibilityDatabaseOnly(string? batch)
    {
        if (batch is null)
            return false;

        var sawSdbinst = false;

        foreach (var raw in batch.Split('\n'))
        {
            var line = raw.Trim().TrimStart('@').Trim();

            if (line.Length == 0 || HarmlessLinePattern().IsMatch(line))
                continue;

            if (SdbinstLinePattern().IsMatch(line))
            {
                sawSdbinst = true;
                continue;
            }

            return false;
        }

        return sawSdbinst;
    }

    [GeneratedRegex(@"^dxsetup\.exe$", RegexOptions.IgnoreCase)]
    private static partial Regex DirectXPattern();

    [GeneratedRegex(@"^vc_?redist", RegexOptions.IgnoreCase)]
    private static partial Regex VisualCppPattern();

    [GeneratedRegex(@"^oalinst", RegexOptions.IgnoreCase)]
    private static partial Regex OpenALPattern();

    [GeneratedRegex(@"^(dotnetfx|ndp\d|dotnet-|windowsdesktop-runtime)", RegexOptions.IgnoreCase)]
    private static partial Regex DotNetPattern();

    [GeneratedRegex(@"^physx", RegexOptions.IgnoreCase)]
    private static partial Regex PhysXPattern();

    [GeneratedRegex(@"^xnafx", RegexOptions.IgnoreCase)]
    private static partial Regex XnaPattern();

    [GeneratedRegex(@"\.(bat|cmd)$", RegexOptions.IgnoreCase)]
    private static partial Regex BatchPattern();

    [GeneratedRegex(@"^(echo(\s.*|\.)?|rem(\s.*)?|::.*|:\w+|sleep\s+\d+|timeout(\s.*)?|exit(\s.*)?|cls|pause|cd(\s.*)?|cd/d.*|pushd(\s.*)?|popd)$", RegexOptions.IgnoreCase)]
    private static partial Regex HarmlessLinePattern();

    [GeneratedRegex(@"^sdbinst(\.exe)?\s", RegexOptions.IgnoreCase)]
    private static partial Regex SdbinstLinePattern();
}
