namespace Sancho.Tests;

public class PathSearchTests
{
    [Fact]
    public void Find_CmdShimInOneOfTheEntries_ReturnsItsFullPath()
    {
        using var temporary = new TemporaryDirectory();
        var folder = temporary.CreateSubdirectory("bin");
        var shim = Path.Combine(folder, "fakeagent.cmd");
        File.WriteAllText(shim, "@echo off");

        var found = PathSearch.Find("fakeagent", $"C:\\missing{Path.PathSeparator}{folder}");

        Assert.Equal(shim, found);
    }

    [Fact]
    public void Find_QuotedAndEmptyEntries_ReturnsTheFile()
    {
        using var temporary = new TemporaryDirectory();
        var folder = temporary.CreateSubdirectory("bin");
        var shim = Path.Combine(folder, "fakeagent.cmd");
        File.WriteAllText(shim, "@echo off");

        var found = PathSearch.Find("fakeagent", $"{Path.PathSeparator}\"{folder}\"{Path.PathSeparator}");

        Assert.Equal(shim, found);
    }

    [Fact]
    public void Find_CommandNotInPath_ReturnsNull()
    {
        using var temporary = new TemporaryDirectory();
        var folder = temporary.CreateSubdirectory("bin");

        Assert.Null(PathSearch.Find("fakeagent", folder));
    }
}
