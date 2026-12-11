using LANCommander.Amazon.Fuel;

namespace LANCommander.Amazon.Tests;

public class FuelReaderTests
{
    [Fact]
    public void Reads_main_with_store_argument()
    {
        var fuel = FuelReader.Parse(Fixture.Fuel("caravan"));

        Assert.Equal("2", fuel.SchemaVersion);
        Assert.Equal("CaravanSandWitch.exe", fuel.Main!.Command);
        Assert.Equal(["PCStore=NoStore"], fuel.Main.Args);
        Assert.Null(fuel.Main.WorkingSubdirOverride);
        Assert.Empty(fuel.PostInstall);
        Assert.Empty(fuel.Registry);
        Assert.Empty(fuel.UnknownFields);
    }

    [Fact]
    public void Reads_single_quoted_arguments()
    {
        var fuel = FuelReader.Parse(Fixture.Fuel("cursemonkey"));

        Assert.Equal("Common/ScummVM/scummvm.exe", fuel.Main!.Command);
        Assert.Equal(["-c", "monkey3.ini", "monkey3"], fuel.Main.Args);
    }

    [Fact]
    public void Reads_post_install_with_valid_returns()
    {
        var fuel = FuelReader.Parse(Fixture.Fuel("swag"));

        Assert.Equal(3, fuel.PostInstall.Count);
        Assert.Equal("dependencies/VS/vcredist_x64.exe", fuel.PostInstall[0].Command);
        Assert.Equal(["/q", "/norestart"], fuel.PostInstall[0].Args);
        Assert.Equal([0, 5100], fuel.PostInstall[0].ValidReturns);
        Assert.Equal("dependencies/DirectX/DXSETUP.exe", fuel.PostInstall[2].Command);
        Assert.Empty(fuel.PostInstall[2].ValidReturns);
        Assert.False(fuel.PostInstall[2].AlwaysRun);
    }

    [Fact]
    public void Reads_registry()
    {
        var fuel = FuelReader.Parse(Fixture.Fuel("escapemonkey"));

        Assert.Equal("Monkey4Launcher.exe", fuel.Main!.Command);
        Assert.Equal(["Install.bat", "dependencies/DirectX/DXSETUP.exe"], fuel.PostInstall.Select(step => step.Command));
        Assert.Equal(2, fuel.Registry.Count);

        var strings = fuel.Registry[0];
        Assert.Equal(@"HKEY_CURRENT_USER\SOFTWARE\LucasArts Entertainment Company LLC\Monkey4\Retail", strings.Key);
        Assert.Equal("STRING", strings.Type);
        Assert.Equal("WRITE", strings.Operation);
        Assert.Equal(10, strings.Values.Count);
        Assert.Equal(@"%game.installpath%\Monkey4.exe", strings.Values["executable"]);
        Assert.Equal(@".\SysCheck.exe", strings.Values["Analyze Path"]);

        var dwords = fuel.Registry[1];
        Assert.Equal("DWORD", dwords.Type);
        Assert.Equal("599924", dwords.Values["Magic"]);
    }

    [Fact]
    public void Handles_json5_details()
    {
        const string text = """
            // comment with an 'apostrophe'
            {
              SchemaVersion: '2',
              /* block */ Main: { Command: 'bin\\Game.exe', Args: ['say "hi"', 'it\'s',], WorkingSubdirOverride: 'bin', },
              PostInstall: [ { Command: "setup.exe", ValidReturns: [0, 3010, 5100], AlwaysRun: true }, ],
              Extra: null,
              Something: 1,
            }
            """;

        var fuel = FuelReader.Parse(text);

        Assert.Equal("bin/Game.exe", fuel.Main!.Command);
        Assert.Equal(["say \"hi\"", "it's"], fuel.Main.Args);
        Assert.Equal("bin", fuel.Main.WorkingSubdirOverride);
        Assert.Equal([0, 3010, 5100], fuel.PostInstall[0].ValidReturns);
        Assert.True(fuel.PostInstall[0].AlwaysRun);
        Assert.Equal(["Extra", "Something"], fuel.UnknownFields);
    }

    [Fact]
    public void Rejects_broken_files()
    {
        Assert.Throws<FormatException>(() => FuelReader.Parse("{ Main: { Args: [] } }"));
        Assert.Throws<FormatException>(() => FuelReader.Parse("{ Main: "));
    }
}

public class FuelLibraryTests
{
    // Every fuel.json from a real 88-game library (amazon-probe survey, December 2026).
    public static TheoryData<string> AllFiles() =>
        new(Directory.GetFiles(Fixture.PathOf("fuel-all"), "*.json").Select(Path.GetFileName).Order()!);

    [Theory]
    [MemberData(nameof(AllFiles))]
    public void Every_real_fuel_json_reads(string file)
    {
        var fuel = FuelReader.Parse(File.ReadAllText(Fixture.PathOf("fuel-all", file)));

        Assert.Equal("2", fuel.SchemaVersion);
        Assert.NotNull(fuel.Main);
        Assert.EndsWith(".exe", fuel.Main.Command, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain('\\', fuel.Main.Command);
        Assert.Empty(fuel.UnknownFields);
        Assert.All(fuel.PostInstall, step => Assert.DoesNotContain('\\', step.Command));
    }

    [Fact]
    public void Covers_the_variants_seen()
    {
        var all = Directory.GetFiles(Fixture.PathOf("fuel-all"), "*.json")
            .Select(path => FuelReader.Parse(File.ReadAllText(path)))
            .ToList();

        Assert.Equal(88, all.Count);
        Assert.Equal(59, all.Count(fuel => fuel.PostInstall.Count == 0));
        Assert.Equal(25, all.Count(fuel => fuel.PostInstall.Any(step => step.Command.EndsWith("DXSETUP.exe", StringComparison.OrdinalIgnoreCase))));
        Assert.Single(all, fuel => fuel.Registry.Count > 0);
        Assert.Equal(5, all.Count(fuel => fuel.Main!.Args.Count > 0));
    }
}
