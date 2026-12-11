using LANCommander.Amazon.Paths;

namespace LANCommander.Amazon.Tests;

public class PathTests
{
    [Theory]
    [InlineData(@"Textures\spago\C/3130.m4b", "Textures/spago/C/3130.m4b")]
    [InlineData(@".\SysCheck.exe", "SysCheck.exe")]
    [InlineData(@"\a\\b\.\c", "a/b/c")]
    [InlineData(".", "")]
    public void Normalizes(string input, string expected) => Assert.Equal(expected, GamePath.Normalize(input));

    [Fact]
    public void Refuses_to_leave_the_game_folder() =>
        Assert.Throws<ArgumentException>(() => GamePath.Normalize(@"..\Windows\win.ini"));

    [Fact]
    public void Merges_folders_that_differ_in_case()
    {
        var merger = new CaseMerger();

        Assert.Equal("Game/System/a.u", merger.Merge("Game/System/a.u"));
        Assert.Equal("Game/System/b.u", merger.Merge("Game/system/b.u"));
        Assert.Equal("Game/System/Sub/c.u", merger.Merge("game/SYSTEM/Sub/c.u"));

        // Same name in another folder is not a conflict.
        Assert.Equal("Other/system/d.u", merger.Merge("Other/system/d.u"));

        // File names are left alone.
        Assert.Equal("Game/System/A.U", merger.Merge("Game/System/A.U"));

        var conflicts = merger.Conflicts;
        Assert.Equal(2, conflicts.Count);
        Assert.Equal("", conflicts[0].Parent);
        Assert.Equal("Game", conflicts[0].Chosen);
        Assert.Equal(["game"], conflicts[0].Merged);
        Assert.Equal("Game", conflicts[1].Parent);
        Assert.Equal("System", conflicts[1].Chosen);
        Assert.Equal(["SYSTEM", "system"], conflicts[1].Merged);
    }
}
