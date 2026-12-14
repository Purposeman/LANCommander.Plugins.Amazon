using System.IO.Compression;
using System.Management.Automation;
using System.Management.Automation.Language;
using System.Text.Json;
using LANCommander.Amazon.Fuel;
using LANCommander.Amazon.Library;
using LANCommander.Amazon.Manifests;
using LANCommander.Amazon.Packaging;
using LANCommander.SDK.Enums;
using LANCommander.SDK.Helpers;
using Sdk = LANCommander.SDK.Models.Manifest;

namespace LANCommander.Amazon.Tests;

/// <summary>The whole 88-game library from the survey: manifests, fuel.json and versions.</summary>
internal static class Library
{
    public const string EscapeInstallBat = "@ECHO OFF\r\nSDBInst -q \"Monkey4.sdb\"\r\n\r\nSLEEP 5\r\n\r\nexit\r\n";

    private static readonly Lazy<IReadOnlyList<Entitlement>> Entitlements =
        new(() => EntitlementReader.ReadList(Fixture.Text("library-all.json")));

    private static readonly Lazy<Dictionary<string, string>> Versions =
        new(() => JsonSerializer.Deserialize<Dictionary<string, string>>(Fixture.Text("versions-all.json"))!);

    public static IEnumerable<string> ProductIds => Entitlements.Value.Select(game => game.Product.Id);

    public static PackageInput Input(string titleOrId, IReadOnlyDictionary<string, string>? textFiles = null)
    {
        var game = Entitlements.Value.Single(game => game.Product.Id == titleOrId || game.Product.Title == titleOrId);
        var id = game.Product.Id;

        return new PackageInput(
            game,
            Versions.Value[id],
            AmazonManifestReader.Read(File.ReadAllBytes(Fixture.PathOf("manifests-all", $"{id}.raw"))),
            FuelReader.Parse(File.ReadAllText(Fixture.PathOf("fuel-all", $"{id}.json"))),
            textFiles ?? new Dictionary<string, string>());
    }

    public static PackageInput Escape() =>
        Input("Escape from Monkey Island", new Dictionary<string, string> { ["Install.bat"] = EscapeInstallBat });
}

public class DependencyTests
{
    [Theory]
    [InlineData("dependencies/DirectX/DXSETUP.exe", DependencyKind.DirectX)]
    [InlineData("dependencies/VS/vcredist_x64.exe", DependencyKind.VisualCpp)]
    [InlineData("dependencies/vc_redist.x86.exe", DependencyKind.VisualCpp)]
    [InlineData("dependencies/vcredist_x86_2010.exe", DependencyKind.VisualCpp)]
    [InlineData("dependencies/oalinst.exe", DependencyKind.OpenAL)]
    [InlineData("_CommonRedist/DotNet/dotNetFx40_Full_x86_x64.exe", DependencyKind.DotNet)]
    [InlineData("PhysX_SystemSoftware.exe", DependencyKind.PhysX)]
    [InlineData("setup.exe", DependencyKind.Unknown)]
    public void Recognises_installers(string command, DependencyKind kind) =>
        Assert.Equal(kind, DependencyClassifier.Classify(new FuelPostInstall(command, [], [], false), _ => null).Kind);

    [Theory]
    [InlineData(Library.EscapeInstallBat, true)]
    [InlineData("sdbinst.exe -q game.sdb\nsdbinst -q other.sdb", true)]
    [InlineData("@echo off\r\nrem nothing\r\n", false)]
    [InlineData("SDBInst -q \"Monkey4.sdb\"\r\ncopy a b\r\n", false)]
    [InlineData(null, false)]
    public void Recognises_compatibility_database_batches(string? batch, bool expected) =>
        Assert.Equal(expected, DependencyClassifier.IsCompatibilityDatabaseOnly(batch));
}

public class PlannerTests
{
    public static TheoryData<string> AllGames() => new(Library.ProductIds);

    [Theory]
    [MemberData(nameof(AllGames))]
    public void Every_game_in_the_library_plans(string productId)
    {
        var input = Library.Input(productId);
        var plan = PackagePlanner.Plan(input);

        Assert.NotEmpty(plan.Files);
        Assert.Equal(input.Manifest.Files.Count, plan.Files.Count + plan.Excluded.Count);
        Assert.Contains(plan.Files, item => item.File.Path == plan.Main.Command);
        Assert.DoesNotContain(plan.Warnings, warning => warning.Contains("isn't in the download"));
        Assert.DoesNotContain(plan.Warnings, warning => warning.Contains("SDK"));
        Assert.All(plan.Scripts, script => AssertParses(script.Contents));
    }

    [Fact]
    public void Leaves_out_directx_and_visual_cpp_when_the_runtime_pack_is_linked()
    {
        var plan = PackagePlanner.Plan(Library.Input("Squirrel with a Gun"));

        Assert.All(plan.Steps, step => Assert.True(step.IsCommonRuntime));
        Assert.Empty(plan.Scripts);
        Assert.Contains(plan.Excluded, file => file.File.Path == "dependencies/VS/vcredist_x64.exe");
        Assert.Contains(plan.Excluded, file => file.File.Path == "dependencies/DirectX/DXSETUP.exe");
        Assert.DoesNotContain(plan.Files, item => item.File.Path.StartsWith("dependencies/", StringComparison.Ordinal));
        Assert.Contains("Left out:", plan.Report);
    }

    [Fact]
    public void Keeps_and_runs_installers_without_the_runtime_pack()
    {
        var plan = PackagePlanner.Plan(Library.Input("Squirrel with a Gun"), new PackageOptions { RuntimePackLinked = false });

        Assert.Empty(plan.Excluded);
        var install = Assert.Single(plan.Scripts);
        Assert.Equal(ScriptType.Install, install.Type);
        Assert.Equal(RuntimePlatform.Windows, install.Platforms);
        Assert.True(install.RequiresAdmin);
        Assert.Contains("Invoke-Step 'dependencies\\VS\\vcredist_x64.exe' @('/q', '/norestart') @(0, 5100)", install.Contents);
        Assert.Contains(plan.Warnings, warning => warning.Contains("No Runtime Pack"));
    }

    [Fact]
    public void Escape_from_Monkey_Island_gets_registry_and_a_windows_only_sdbinst()
    {
        var plan = PackagePlanner.Plan(Library.Escape());

        Assert.Equal(DependencyKind.CompatibilityDatabase, plan.Steps.Single(step => step.Step.Command == "Install.bat").Kind);

        var beforeStart = Assert.Single(plan.Scripts, script => script.Type == ScriptType.BeforeStart);
        Assert.Equal(RuntimePlatform.None, beforeStart.Platforms);
        Assert.Contains("Invoke-InPrefix -RegFile $reg -Once", beforeStart.Contents);
        Assert.DoesNotContain("Install.bat", beforeStart.Contents);

        var install = Assert.Single(plan.Scripts, script => script.Type == ScriptType.Install);
        Assert.Equal(RuntimePlatform.Windows, install.Platforms);
        Assert.StartsWith("# Requires Admin", install.Contents);
        Assert.Contains("Invoke-Step 'Install.bat' @('/silent') @(0)", install.Contents);

        Assert.Contains(plan.Files, item => item.File.Path == "Install.bat");
        Assert.Contains(plan.Files, item => item.File.Path == "Monkey4.sdb");
        Assert.Equal(157, plan.Excluded.Count(file => file.File.Path.StartsWith("dependencies/DirectX/", StringComparison.Ordinal)));
        Assert.Contains(plan.Warnings, warning => warning.Contains("compatibility database"));
    }

    [Fact]
    public void Escape_from_Monkey_Island_without_the_batch_contents_runs_it_everywhere()
    {
        var plan = PackagePlanner.Plan(Library.Input("Escape from Monkey Island"));

        var beforeStart = Assert.Single(plan.Scripts);
        Assert.Contains("Invoke-InPrefix 'Install.bat' -ArgumentList @('/silent') -Once", beforeStart.Contents);
        Assert.Contains(plan.Warnings, warning => warning.Contains("Install.bat /silent is not a known redistributable"));
    }

    [Fact]
    public void OpenAL_runs_on_linux_and_its_installer_stays()
    {
        var plan = PackagePlanner.Plan(Library.Input("Baldur's Gate: Enhanced Edition"));

        var beforeStart = Assert.Single(plan.Scripts);
        Assert.Contains("if ($IsLinux) {", beforeStart.Contents);
        Assert.Contains("Invoke-InPrefix 'dependencies/oalinst.exe' -ArgumentList @('/quiet', '/norestart') -Once", beforeStart.Contents);
        Assert.Contains(plan.Files, item => item.File.Path == "dependencies/oalinst.exe");
        Assert.Empty(plan.Excluded);
    }

    [Fact]
    public void Mac_metadata_is_left_out()
    {
        var plan = PackagePlanner.Plan(Library.Input("Wall World 2"));

        // 230 AppleDouble files (._*) and 3 .DS_Store.
        Assert.Equal(230, plan.Excluded.Count(file => Path.GetFileName(file.File.Path).StartsWith("._", StringComparison.Ordinal)));
        Assert.Equal(233, plan.Excluded.Count(file => file.Reason == "macOS metadata"));
        Assert.DoesNotContain(plan.Files, item => Path.GetFileName(item.File.Path).StartsWith("._", StringComparison.Ordinal));
    }

    [Fact]
    public void Games_without_post_install_get_no_scripts()
    {
        var plan = PackagePlanner.Plan(Library.Input("Caravan SandWitch"));

        Assert.Empty(plan.Scripts);
        Assert.Empty(plan.Excluded);
        Assert.Empty(plan.Warnings);
    }

    [Fact]
    public void Across_the_library()
    {
        var plans = Library.ProductIds.Select(id => PackagePlanner.Plan(Library.Input(id))).ToList();

        // With the Runtime Pack, only Escape (registry + Install.bat), KOTOR II (Install.bat) and
        // Baldur's Gate (OpenAL) need scripts.
        Assert.Equal(3, plans.Count(plan => plan.Scripts.Count > 0));
        Assert.True(plans.Sum(plan => plan.ExcludedSize) > 2_000_000_000);
    }

    internal static void AssertParses(string script)
    {
        Parser.ParseInput(script, out _, out var errors);
        Assert.True(errors.Length == 0, string.Join("\n", errors.Select(error => $"{error.Extent.StartLineNumber}: {error.Message}")) + "\n" + script);
    }
}

public class ScriptRunTests : IDisposable
{
    private readonly string _install = Directory.CreateTempSubdirectory("amazon-pkg-").FullName;

    public void Dispose() => Directory.Delete(_install, recursive: true);

    /// <summary>Runs a generated script with Invoke-InPrefix replaced by a recorder.</summary>
    private List<string> Run(string script)
    {
        using var shell = PowerShell.Create();
        shell.Runspace.SessionStateProxy.SetVariable("InstallDirectory", _install);
        shell.AddScript("""
            $global:calls = [System.Collections.Generic.List[string]]::new()
            function Invoke-InPrefix {
                param([string] $FilePath, [string[]] $ArgumentList, [string] $RegFile, [switch] $Once)
                if ($RegFile) { $global:calls.Add("reg:" + [IO.File]::ReadAllText($RegFile)) }
                else { $global:calls.Add("run:" + $FilePath + "|" + ($ArgumentList -join ' ') + "|" + $Once) }
                0
            }
            """).Invoke();
        shell.Commands.Clear();
        shell.AddScript(script).Invoke();

        Assert.True(shell.Streams.Error.Count == 0, string.Join("\n", shell.Streams.Error));
        Assert.Empty(shell.Streams.Warning);

        shell.Commands.Clear();
        return shell.AddScript("$global:calls").Invoke().Select(item => item.ToString()).ToList();
    }

    [Fact]
    public void Escape_registry_script_writes_a_reg_file_with_the_prefix_path()
    {
        var script = PackagePlanner.Plan(Library.Escape()).Scripts.Single(s => s.Type == ScriptType.BeforeStart);

        var call = Assert.Single(Run(script.Contents));
        var gamePath = "Z:" + _install.Replace('/', '\\');
        var escaped = gamePath.Replace("\\", "\\\\");

        Assert.StartsWith("reg:Windows Registry Editor Version 5.00", call);
        Assert.Contains(@"[HKEY_CURRENT_USER\SOFTWARE\LucasArts Entertainment Company LLC\Monkey4\Retail]", call);
        Assert.Contains($"\"Install Path\"=\"{escaped}\"", call);
        Assert.Contains($"\"executable\"=\"{escaped}\\\\Monkey4.exe\"", call);
        Assert.Contains($"\"Source Dir\"=\"{escaped}\\\\\"", call);
        Assert.Contains("\"Analyze Path\"=\".\\\\SysCheck.exe\"", call);
        Assert.Contains("\"GUID\"=\"{00000000-0000-0000-0000-000000000000}\"", call);
        Assert.Contains("\"Installed\"=dword:00000002", call);
        Assert.Contains("\"Magic\"=dword:00092774", call);
        Assert.Equal(15, call.Split('\n').Count(line => line.StartsWith('"')));
    }

    [Fact]
    public void Linux_steps_run_through_invoke_in_prefix()
    {
        var script = PackagePlanner.Plan(Library.Input("Baldur's Gate: Enhanced Edition")).Scripts.Single();

        Assert.Equal(["run:dependencies/oalinst.exe|/quiet /norestart|True"], Run(script.Contents));
    }
}

public class ManifestAndLcxTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("amazon-lcx-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void Maps_the_game()
    {
        var input = Library.Input("The Curse of Monkey Island");
        var plan = PackagePlanner.Plan(input);
        var game = GameManifestMapper.Map(input.Game, input.VersionId, plan, [new RedistributableLink(Guid.Empty, "Runtime Pack")]);

        Assert.Equal("The Curse of Monkey Island", game.Title);
        Assert.Equal("Curse of Monkey Island, The", game.SortTitle);
        Assert.Equal(input.VersionId, game.Version);
        Assert.Contains(game.ExternalIds, id => id is { Provider: "Amazon", ExternalId: Fixture.CurseMonkey });
        Assert.Contains(game.ExternalIds, id => id is { Provider: "Steam", ExternalId: "730820" });
        Assert.Equal("Runtime Pack", Assert.Single(game.Redistributables).Name);

        var action = Assert.Single(game.Actions);
        Assert.Equal("{InstallDir}/Common/ScummVM/scummvm.exe", action.Path);
        Assert.Equal("-c monkey3.ini monkey3", action.Arguments);
        Assert.Equal("{InstallDir}", action.WorkingDirectory);
        Assert.Equal(ActionType.Primary, action.Type);
        Assert.Null(game.Notes);
        Assert.Contains("Imported from Amazon Games", GameManifestMapper.Map(input.Game, input.VersionId, plan, [], new PackageOptions { ReportInNotes = true }).Notes);
        Assert.Equal("Mine", GameManifestMapper.Map(input.Game, input.VersionId, plan, [], new PackageOptions { Notes = "Mine" }).Notes);
    }

    [Fact]
    public void Report_file_name_steps_aside_for_a_game_file()
    {
        var plan = PackagePlanner.Plan(Library.Escape());
        Assert.Equal("Amazon-import.txt", AmazonPackageBuilder.ReportEntryName("Amazon-import.txt", plan));

        var taken = plan with { Files = [.. plan.Files, plan.Files[0] with { TargetPath = "amazon-IMPORT.txt" }] };
        Assert.Equal("Amazon-import (2).txt", AmazonPackageBuilder.ReportEntryName("Amazon-import.txt", taken));
    }

    [Theory]
    [InlineData("Disney•Pixar WALL-E", "Disney•Pixar WALL-E")]
    [InlineData("Warhammer 40,000: Space Marine", "Warhammer 40,000 Space Marine")]
    [InlineData("Chicken Police - Paint it RED!", "Chicken Police - Paint it RED!")]
    public void Folder_names_are_valid_on_windows(string title, string folder) =>
        Assert.Equal(folder, GameManifestMapper.DirectoryName(title));

    [Fact]
    public async Task Writes_a_package_the_sdk_can_read()
    {
        // A small fake game: the Escape plan, with only a few files on disk.
        var input = Library.Escape();
        var plan = PackagePlanner.Plan(input);
        var sample = plan.Files.Take(3).ToList();
        plan = plan with { Files = sample };

        var files = Path.Combine(_folder, "files");
        foreach (var item in sample)
        {
            var path = Path.Combine(files, item.TargetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, item.File.Path);
        }

        var output = Path.Combine(_folder, "game.lcx");
        var result = await AmazonPackageBuilder.BuildAsync(input, plan, files, output, []);

        using var zip = ZipFile.OpenRead(output);
        var manifestText = new StreamReader(zip.GetEntry("Manifest.yml")!.Open()).ReadToEnd();
        var manifest = ManifestHelper.Deserialize<Sdk.Game>(manifestText);

        Assert.Equal("Escape from Monkey Island", manifest.Title);
        Assert.Equal(2, manifest.Scripts.Count);
        Assert.Contains(manifest.Scripts, script => script is { Type: ScriptType.Install, Platforms: RuntimePlatform.Windows, RequiresAdmin: true });
        Assert.Contains(manifest.Scripts, script => script is { Type: ScriptType.BeforeStart, Platforms: RuntimePlatform.None });

        foreach (var script in manifest.Scripts)
            Assert.NotNull(zip.GetEntry($"Scripts/{script.Id}"));

        var archive = Assert.Single(manifest.Archives);
        var archiveEntry = zip.GetEntry($"Archives/{archive.Id}")!;

        // Stored, not deflated a second time.
        Assert.Equal(archiveEntry.Length, archiveEntry.CompressedLength);

        using var inner = new ZipArchive(archiveEntry.Open());
        Assert.Equal(sample.Select(item => item.TargetPath).Append("Amazon-import.txt").Order(StringComparer.Ordinal), inner.Entries.Select(entry => entry.FullName).Order(StringComparer.Ordinal));
        Assert.Equal(result.Game.Id, manifest.Id);
    }
}

public class DotNetDetectorTests
{
    private static byte[] ManagedAssembly() => File.ReadAllBytes(typeof(DotNetDetector).Assembly.Location);

    [Fact]
    public void Reads_the_runtime_of_a_managed_assembly()
    {
        Assert.Equal("v4.0.30319", DotNetDetector.RuntimeVersion(ManagedAssembly()));
        Assert.False(DotNetDetector.NeedsFramework35("v4.0.30319"));
    }

    [Fact]
    public void Recognises_a_dotnet_2_program()
    {
        // The same assembly with its metadata version string changed, as a .NET 2.0–3.5 build has it.
        var bytes = ManagedAssembly();
        var at = bytes.AsSpan().IndexOf("v4.0.30319"u8);
        "v2.0.50727"u8.CopyTo(bytes.AsSpan(at));

        Assert.Equal("v2.0.50727", DotNetDetector.RuntimeVersion(bytes));
        Assert.True(DotNetDetector.NeedsFramework35("v2.0.50727"));
    }

    [Fact]
    public void Native_and_non_pe_files_are_not_dotnet()
    {
        // A bare PE32 header with no CLR directory.
        var native = new byte[0x40 + 4 + 20 + 224];
        native[0] = (byte)'M'; native[1] = (byte)'Z';
        native[0x3C] = 0x40;
        "PE\0\0"u8.CopyTo(native.AsSpan(0x40));
        native[0x40 + 4 + 16] = 224;           // optional header size
        native[0x40 + 24] = 0x0B; native[0x40 + 25] = 0x01;  // PE32

        Assert.Null(DotNetDetector.RuntimeVersion(native));
        Assert.Null(DotNetDetector.RuntimeVersion("#!/bin/sh"u8));
        Assert.Null(DotNetDetector.RuntimeVersion(ManagedAssembly()[..300]));
    }

    [Fact]
    public void A_dotnet_2_launcher_without_the_runtime_pack_gets_a_warning()
    {
        var bytes = ManagedAssembly();
        "v2.0.50727"u8.CopyTo(bytes.AsSpan(bytes.AsSpan().IndexOf("v4.0.30319"u8)));
        var input = Library.Escape() with { MainExecutable = bytes };

        var without = PackagePlanner.Plan(input, new PackageOptions { RuntimePackLinked = false });
        Assert.Contains(without.Warnings, warning => warning.Contains(".NET Framework 3.5"));

        var with = PackagePlanner.Plan(input);
        Assert.DoesNotContain(with.Warnings, warning => warning.Contains(".NET"));
        Assert.Contains(".NET Framework 3.5", with.Report);
    }

    [Fact]
    public void Picks_small_main_executables_to_read()
    {
        Assert.Equal("Monkey4Launcher.exe", PackagePlanner.MainExecutableToRead(Library.Escape())?.Path);

        // Large game executables aren't fetched early.
        var bigMain = Library.Input("Warhammer 40,000: Space Marine");
        Assert.True(bigMain.Manifest.Files.Single(file => file.Path == bigMain.Fuel.Main!.Command).Size > 8 * 1024 * 1024);
        Assert.Null(PackagePlanner.MainExecutableToRead(bigMain));
    }
}
