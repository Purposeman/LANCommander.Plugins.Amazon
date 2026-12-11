using System.Globalization;
using System.Text;
using LANCommander.Amazon.Fuel;
using LANCommander.Amazon.Paths;
using LANCommander.SDK.Enums;

namespace LANCommander.Amazon.Packaging;

/// <summary>
/// Writes the package's scripts. They use the fork's <c>Invoke-InPrefix</c>, which runs a program or
/// .reg file directly on Windows and in the game's Wine prefix on Linux, and with <c>-Once</c> only
/// the first time.
/// </summary>
internal static class ScriptComposer
{
    private const string RegistryFile = ".lancommander/amazon/registry.reg";

    /// <summary>
    /// The Before Start script, run on every platform: registry values, and steps that must run in
    /// the game's own environment (in its prefix on Linux). Null when there is nothing to do.
    /// </summary>
    public static PlannedScript? BeforeStart(
        string title,
        IReadOnlyList<FuelRegistryEntry> registry,
        IReadOnlyList<ClassifiedStep> everywhere,
        IReadOnlyList<ClassifiedStep> linuxOnly,
        ICollection<string> warnings)
    {
        if (registry.Count == 0 && everywhere.Count == 0 && linuxOnly.Count == 0)
            return null;

        var script = new StringBuilder();

        script.AppendLine("<#")
            .AppendLine($"  {PowerShellText.Comment(title)}: generated from fuel.json by the Amazon Games plugin.")
            .AppendLine("  Runs before every start. Each step runs once – directly on Windows, in the game's")
            .AppendLine("  Wine prefix on Linux (Invoke-InPrefix -Once) – and again only if the prefix is recreated.")
            .AppendLine("#>")
            .AppendLine();

        if (registry.Count > 0)
            AppendRegistry(script, registry, warnings);

        if (everywhere.Count > 0)
        {
            script.AppendLine("#region PostInstall");

            foreach (var step in everywhere)
                AppendInPrefix(script, step.Step, "");

            script.AppendLine("#endregion").AppendLine();
        }

        if (linuxOnly.Count > 0)
        {
            script.AppendLine("#region PostInstall on Linux only (on Windows the Runtime Pack covers it)")
                .AppendLine("if ($IsLinux) {");

            foreach (var step in linuxOnly)
                AppendInPrefix(script, step.Step, "    ");

            script.AppendLine("}")
                .AppendLine("#endregion")
                .AppendLine();
        }

        return new PlannedScript(ScriptType.BeforeStart, RuntimePlatform.None, false, script.ToString().TrimEnd() + Environment.NewLine);
    }

    /// <summary>
    /// The Install script for Windows: programs that need administrator rights and only make sense
    /// on Windows. Null when there are none.
    /// </summary>
    public static PlannedScript? WindowsInstall(string title, IReadOnlyList<ClassifiedStep> steps)
    {
        if (steps.Count == 0)
            return null;

        var script = new StringBuilder();

        script.AppendLine("# Requires Admin")
            .AppendLine("<#")
            .AppendLine($"  {PowerShellText.Comment(title)}: generated from fuel.json by the Amazon Games plugin.")
            .AppendLine("  Windows only. Runs fuel.json PostInstall steps that need administrator rights.")
            .AppendLine("  A step that fails only gives a warning; the game is installed either way.")
            .AppendLine("#>")
            .AppendLine()
            .AppendLine("function Invoke-Step([string] $File, [string[]] $Arguments, [int[]] $ValidReturns) {")
            .AppendLine("    $path = Join-Path $InstallDirectory $File")
            .AppendLine("    if (-not (Test-Path $path)) { Write-Warning \"Not found: $File\"; return }")
            .AppendLine("    $quoted = $Arguments | ForEach-Object { if ($_ -match '\\s') { '\"' + $_ + '\"' } else { $_ } }")
            .AppendLine("    if ($path -match '\\.(bat|cmd)$') {")
            .AppendLine("        $start = @{ FilePath = \"$env:SystemRoot\\System32\\cmd.exe\"; ArgumentList = @('/c', ('\"\"' + $path + '\" ' + ($quoted -join ' ') + '\"')) }")
            .AppendLine("    } else {")
            .AppendLine("        $start = @{ FilePath = $path }")
            .AppendLine("        if ($quoted) { $start.ArgumentList = $quoted }")
            .AppendLine("    }")
            .AppendLine("    $process = Start-Process @start -WorkingDirectory (Split-Path $path) -Wait -PassThru -WindowStyle Hidden")
            .AppendLine("    if ($ValidReturns -notcontains $process.ExitCode) { Write-Warning \"$File ended with exit code $($process.ExitCode)\" }")
            .AppendLine("}")
            .AppendLine();

        foreach (var step in steps.Select(classified => classified.Step))
        {
            script.AppendLine($"Invoke-Step {PowerShellText.Literal(GamePath.ToWindows(step.Command))} " +
                              $"{PowerShellText.Array(step.Args)} {PowerShellText.ExitCodes(step.ValidReturns)}");
        }

        return new PlannedScript(ScriptType.Install, RuntimePlatform.Windows, true, script.ToString());
    }

    private static void AppendInPrefix(StringBuilder script, FuelPostInstall step, string indent)
    {
        var arguments = step.Args.Count > 0 ? $" -ArgumentList {PowerShellText.Array(step.Args)}" : "";
        var once = step.AlwaysRun ? "" : " -Once";

        script.AppendLine($"{indent}$code = Invoke-InPrefix {PowerShellText.Literal(step.Command)}{arguments}{once}")
            .AppendLine($"{indent}if ({PowerShellText.ExitCodes(step.ValidReturns)} -notcontains $code) {{ Write-Warning {PowerShellText.Literal($"{step.Command} ended with exit code ")} + $code }}");
    }

    private static void AppendRegistry(StringBuilder script, IReadOnlyList<FuelRegistryEntry> registry, ICollection<string> warnings)
    {
        var lines = new List<string>();
        string? currentKey = null;
        var count = 0;

        foreach (var entry in registry)
        {
            if (!string.Equals(entry.Operation, "WRITE", StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"fuel.json asks for a registry operation the plugin doesn't know ({entry.Operation} on {entry.Key}). It was left out.");
                continue;
            }

            var key = FullKey(entry.Key);

            if (key != currentKey)
            {
                if (currentKey is not null)
                    lines.Add(PowerShellText.Literal(""));

                lines.Add(PowerShellText.Literal($"[{key}]"));
                currentKey = key;
            }

            foreach (var (name, value) in entry.Values)
            {
                var regName = $"\"{EscapeReg(name)}\"=";

                switch (entry.Type)
                {
                    case "STRING":
                        // %game.installpath% is filled in as the script runs, where the game is.
                        lines.Add($"({PowerShellText.Literal(regName)} + (RegString {PowerShellText.Literal(value)}))");
                        count++;
                        break;

                    case "DWORD" when TryDword(value, out var number):
                        lines.Add(PowerShellText.Literal($"{regName}dword:{number:x8}"));
                        count++;
                        break;

                    default:
                        warnings.Add($"fuel.json writes registry value \"{name}\" as {entry.Type} {value}, which the plugin can't write. It was left out.");
                        break;
                }
            }
        }

        script.AppendLine($"#region Registry (fuel.json \"Registry\", {count} values)")
            .AppendLine("# The game's folder as Windows programs see it: as is on Windows, drive Z: in a Wine prefix.")
            .AppendLine("$gamePath = if ($IsWindows) { $InstallDirectory.TrimEnd('\\', '/') } else { 'Z:' + $InstallDirectory.TrimEnd('/').Replace('/', '\\') }")
            .AppendLine("function RegString([string] $Text) {")
            .AppendLine($"    $Text = $Text.Replace({PowerShellText.Literal(FuelReader.InstallPathPlaceholder)}, $gamePath, [StringComparison]::OrdinalIgnoreCase)")
            .AppendLine("    '\"' + $Text.Replace('\\', '\\\\').Replace('\"', '\\\"') + '\"'")
            .AppendLine("}")
            .AppendLine()
            .AppendLine($"$reg = Join-Path $InstallDirectory {PowerShellText.Literal(RegistryFile)}")
            .AppendLine("New-Item -ItemType Directory -Force -Path (Split-Path $reg) | Out-Null")
            .AppendLine("Set-Content -Path $reg -Encoding Unicode -Value @(")
            .AppendLine("    'Windows Registry Editor Version 5.00'")
            .AppendLine("    ''");

        foreach (var line in lines)
            script.AppendLine($"    {line}");

        script.AppendLine(")")
            .AppendLine("$code = Invoke-InPrefix -RegFile $reg -Once")
            .AppendLine("if ($code -ne 0) { Write-Warning \"Writing the registry ended with exit code $code\" }")
            .AppendLine("#endregion")
            .AppendLine();
    }

    private static bool TryDword(string value, out uint number)
    {
        if (uint.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out number))
            return true;

        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var signed))
        {
            number = unchecked((uint)signed);
            return true;
        }

        return value.StartsWith("0x", StringComparison.OrdinalIgnoreCase)
            && uint.TryParse(value[2..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out number);
    }

    private static string EscapeReg(string text) => text.Replace("\\", "\\\\").Replace("\"", "\\\"");

    private static string FullKey(string key)
    {
        var slash = key.IndexOf('\\');
        var hive = slash < 0 ? key : key[..slash];
        var rest = slash < 0 ? "" : key[slash..];

        var full = hive.ToUpperInvariant() switch
        {
            "HKCU" => "HKEY_CURRENT_USER",
            "HKLM" => "HKEY_LOCAL_MACHINE",
            "HKCR" => "HKEY_CLASSES_ROOT",
            "HKU" => "HKEY_USERS",
            _ => hive,
        };

        return full + rest;
    }
}
