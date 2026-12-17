using Sancho.Providers;

namespace Sancho.Tests;

public class CursorAgentProviderTests
{
    [Fact]
    public void FindLaunch_InstallerShimsAndTwoVersions_RunsTheNewerVersion()
    {
        using var temporary = new TemporaryDirectory();
        var install = InstallFolder(temporary);
        WriteVersion(install, "2026.09.15-abc1234");
        var newer = WriteVersion(install, "2026.10.01-e373342");

        var launch = CursorAgentProvider.FindLaunch(install);

        Assert.NotNull(launch);
        Assert.Equal(Path.Combine(newer, "node.exe"), launch.Executable);
        Assert.Equal(new[] { Path.Combine(newer, "index.js") }, launch.PrefixArguments);
    }

    [Fact]
    public void FindLaunch_VersionsWithoutZeroPadding_ComparesDatesAsNumbers()
    {
        using var temporary = new TemporaryDirectory();
        var install = InstallFolder(temporary);
        WriteVersion(install, "2026.9.30-aaa111");
        var newer = WriteVersion(install, "2026.10.1-bbb222");

        var launch = CursorAgentProvider.FindLaunch(install);

        Assert.NotNull(launch);
        Assert.Equal(Path.Combine(newer, "node.exe"), launch.Executable);
    }

    [Fact]
    public void FindLaunch_TwoBuildsOnOneDay_RunsTheLaterBuild()
    {
        using var temporary = new TemporaryDirectory();
        var install = InstallFolder(temporary);
        WriteVersion(install, "2026.10.01-08-00-00-abc123");
        var later = WriteVersion(install, "2026.10.01-19-15-00-def456");

        var launch = CursorAgentProvider.FindLaunch(install);

        Assert.NotNull(launch);
        Assert.Equal(Path.Combine(later, "node.exe"), launch.Executable);
    }

    [Fact]
    public void FindLaunch_NewestVersionWithoutNode_RunsTheOlderOne()
    {
        using var temporary = new TemporaryDirectory();
        var install = InstallFolder(temporary);
        var older = WriteVersion(install, "2026.09.15-abc1234");
        var newest = Path.Combine(install, "versions", "2026.10.01-e373342");
        Directory.CreateDirectory(newest);
        File.WriteAllText(Path.Combine(newest, "index.js"), "fixture");

        var launch = CursorAgentProvider.FindLaunch(install);

        Assert.NotNull(launch);
        Assert.Equal(Path.Combine(older, "node.exe"), launch.Executable);
        Assert.Equal(new[] { Path.Combine(older, "index.js") }, launch.PrefixArguments);
    }

    [Fact]
    public void FindLaunch_NodeNextToTheShim_ComesBeforeTheVersions()
    {
        using var temporary = new TemporaryDirectory();
        var install = InstallFolder(temporary);
        File.WriteAllText(Path.Combine(install, "node.exe"), "fixture");
        File.WriteAllText(Path.Combine(install, "index.js"), "fixture");
        WriteVersion(install, "2026.10.01-e373342");

        var launch = CursorAgentProvider.FindLaunch(install);

        Assert.NotNull(launch);
        Assert.Equal(Path.Combine(install, "node.exe"), launch.Executable);
        Assert.Equal(new[] { Path.Combine(install, "index.js") }, launch.PrefixArguments);
    }

    [Fact]
    public void FindLaunch_OnlyAgentShim_IsFound()
    {
        using var temporary = new TemporaryDirectory();
        var install = temporary.CreateSubdirectory("agent");
        File.WriteAllText(Path.Combine(install, "agent.cmd"), "fixture");
        var version = WriteVersion(install, "2026.10.01-e373342");

        var launch = CursorAgentProvider.FindLaunch(install);

        Assert.NotNull(launch);
        Assert.Equal(Path.Combine(version, "node.exe"), launch.Executable);
        Assert.Equal(new[] { Path.Combine(version, "index.js") }, launch.PrefixArguments);
    }

    [Fact]
    public void FindLaunch_AgentShimInTheFirstFolder_CursorAgentShimInTheSecondWins()
    {
        using var temporary = new TemporaryDirectory();
        var first = temporary.CreateSubdirectory("first");
        File.WriteAllText(Path.Combine(first, "agent.cmd"), "fixture");
        WriteVersion(first, "2026.10.01-e373342");
        var second = InstallFolder(temporary);
        var version = WriteVersion(second, "2026.09.15-abc1234");

        var launch = CursorAgentProvider.FindLaunch($"{first}{Path.PathSeparator}{second}");

        Assert.NotNull(launch);
        Assert.Equal(Path.Combine(version, "node.exe"), launch.Executable);
    }

    [Fact]
    public void FindLaunch_NativeExe_RunsItDirectly()
    {
        using var temporary = new TemporaryDirectory();
        var install = InstallFolder(temporary);
        var exe = Path.Combine(install, "cursor-agent.exe");
        File.WriteAllText(exe, "fixture");

        var launch = CursorAgentProvider.FindLaunch(install);

        Assert.NotNull(launch);
        Assert.Equal(exe, launch.Executable);
        Assert.Empty(launch.PrefixArguments);
    }

    [Fact]
    public void FindLaunch_ShimWithoutVersions_ReturnsNull()
    {
        using var temporary = new TemporaryDirectory();
        var install = InstallFolder(temporary);

        Assert.Null(CursorAgentProvider.FindLaunch(install));
    }

    [Fact]
    public void FindLaunch_VersionFolderWithAnotherName_ReturnsNull()
    {
        using var temporary = new TemporaryDirectory();
        var install = InstallFolder(temporary);
        WriteVersion(install, "latest");

        Assert.Null(CursorAgentProvider.FindLaunch(install));
    }

    [Fact]
    public void FindLaunch_NoCursorAgentOnPath_ReturnsNull()
    {
        using var temporary = new TemporaryDirectory();
        var folder = temporary.CreateSubdirectory("bin");

        Assert.Null(CursorAgentProvider.FindLaunch(folder));
    }

    private static string InstallFolder(TemporaryDirectory temporary)
    {
        var folder = temporary.CreateSubdirectory("cursor-agent");
        File.WriteAllText(Path.Combine(folder, "cursor-agent.cmd"), "fixture");
        File.WriteAllText(Path.Combine(folder, "cursor-agent.ps1"), "fixture");
        return folder;
    }

    private static string WriteVersion(string install, string name)
    {
        var folder = Path.Combine(install, "versions", name);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "node.exe"), "fixture");
        File.WriteAllText(Path.Combine(folder, "index.js"), "fixture");
        return folder;
    }
}
