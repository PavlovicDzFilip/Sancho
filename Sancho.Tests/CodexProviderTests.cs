using Sancho.Providers;

namespace Sancho.Tests;

public class CodexProviderTests
{
    [Fact]
    public void FindLaunch_NpmInstall_RunsNodeOnTheEntryPoint()
    {
        using var temporary = new TemporaryDirectory();
        var npm = NpmInstall(temporary);
        var node = temporary.CreateSubdirectory("node");
        File.WriteAllText(Path.Combine(node, "node.exe"), "fixture");

        var launch = CodexProvider.FindLaunch($"{npm}{Path.PathSeparator}{node}");

        Assert.NotNull(launch);
        Assert.Equal(Path.Combine(node, "node.exe"), launch.Executable);
        Assert.Equal(new[] { EntryPoint(npm) }, launch.PrefixArguments);
    }

    [Fact]
    public void FindLaunch_NodeNextToTheShim_ComesFirst()
    {
        using var temporary = new TemporaryDirectory();
        var npm = NpmInstall(temporary);
        File.WriteAllText(Path.Combine(npm, "node.exe"), "fixture");
        var node = temporary.CreateSubdirectory("node");
        File.WriteAllText(Path.Combine(node, "node.exe"), "fixture");

        var launch = CodexProvider.FindLaunch($"{node}{Path.PathSeparator}{npm}");

        Assert.NotNull(launch);
        Assert.Equal(Path.Combine(npm, "node.exe"), launch.Executable);
    }

    [Fact]
    public void FindLaunch_NativeExe_RunsItDirectly()
    {
        using var temporary = new TemporaryDirectory();
        var folder = temporary.CreateSubdirectory("bin");
        var codex = Path.Combine(folder, "codex.exe");
        File.WriteAllText(codex, "fixture");
        File.WriteAllText(Path.Combine(folder, "codex.cmd"), "fixture");

        var launch = CodexProvider.FindLaunch(folder);

        Assert.NotNull(launch);
        Assert.Equal(codex, launch.Executable);
        Assert.Empty(launch.PrefixArguments);
    }

    [Fact]
    public void FindLaunch_ShimWithoutEntryPoint_ReturnsNull()
    {
        using var temporary = new TemporaryDirectory();
        var npm = temporary.CreateSubdirectory("npm");
        File.WriteAllText(Path.Combine(npm, "codex.cmd"), "fixture");
        var node = temporary.CreateSubdirectory("node");
        File.WriteAllText(Path.Combine(node, "node.exe"), "fixture");

        Assert.Null(CodexProvider.FindLaunch($"{npm}{Path.PathSeparator}{node}"));
    }

    [Fact]
    public void FindLaunch_NoNodeAnywhere_ReturnsNull()
    {
        using var temporary = new TemporaryDirectory();
        var npm = NpmInstall(temporary);

        Assert.Null(CodexProvider.FindLaunch(npm));
    }

    [Fact]
    public void FindLaunch_NoCodexOnPath_ReturnsNull()
    {
        using var temporary = new TemporaryDirectory();
        var folder = temporary.CreateSubdirectory("bin");

        Assert.Null(CodexProvider.FindLaunch(folder));
    }

    // An npm install of Codex: the shims, and the entry point they run on node.
    private static string NpmInstall(TemporaryDirectory temporary)
    {
        var folder = temporary.CreateSubdirectory("npm & shims");
        File.WriteAllText(Path.Combine(folder, "codex.cmd"), "fixture");
        File.WriteAllText(Path.Combine(folder, "codex.ps1"), "fixture");
        var entryPoint = EntryPoint(folder);
        Directory.CreateDirectory(Path.GetDirectoryName(entryPoint)!);
        File.WriteAllText(entryPoint, "fixture");
        return folder;
    }

    private static string EntryPoint(string folder) => Path.Combine(folder, "node_modules", "@openai", "codex", "bin", "codex.js");
}
