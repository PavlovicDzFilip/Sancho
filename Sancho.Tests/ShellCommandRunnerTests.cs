using Sancho.Console.LocalCommands;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The deterministic half of the shell adapter: its start configuration and
/// bounded line reader. No host shell is started; real start/encoding/kill is
/// covered by the manual smoke run.
/// </summary>
public class ShellCommandRunnerTests
{
    [Fact]
    public void WindowsStartInfoRunsPowerShellWithEveryStreamRedirected()
    {
        var startInfo = ShellCommandRunner.BuildStartInfo("echo hi", @"C:\work", windows: true);

        Assert.Equal("powershell", startInfo.FileName);
        Assert.Equal(@"C:\work", startInfo.WorkingDirectory);
        Assert.False(startInfo.UseShellExecute);
        Assert.True(startInfo.CreateNoWindow);
        Assert.True(startInfo.RedirectStandardInput);
        Assert.True(startInfo.RedirectStandardOutput);
        Assert.True(startInfo.RedirectStandardError);
        Assert.Equal("utf-8", startInfo.StandardOutputEncoding!.WebName);
        Assert.Equal("utf-8", startInfo.StandardErrorEncoding!.WebName);
        Assert.Equal(["-NoProfile", "-NonInteractive", "-Command"], startInfo.ArgumentList.Take(3));
        Assert.Contains("echo hi", startInfo.ArgumentList[3]);
        Assert.Contains("OutputEncoding", startInfo.ArgumentList[3]);
    }

    [Fact]
    public void UnixStartInfoRunsBinShDashC()
    {
        var startInfo = ShellCommandRunner.BuildStartInfo("echo hi", "/tmp/work", windows: false);

        Assert.Equal("/bin/sh", startInfo.FileName);
        Assert.Equal("/tmp/work", startInfo.WorkingDirectory);
        Assert.False(startInfo.UseShellExecute);
        Assert.True(startInfo.CreateNoWindow);
        Assert.True(startInfo.RedirectStandardInput);
        Assert.Equal(["-c", "echo hi"], startInfo.ArgumentList);
        Assert.Equal("utf-8", startInfo.StandardOutputEncoding!.WebName);
    }

    [Fact]
    public async Task BoundedReaderTrimsCarriageReturnsAndSplitsLines()
    {
        var lines = await ReadAll("a\r\nb\n");

        Assert.Equal(["a", "b"], lines);
    }

    [Fact]
    public async Task BoundedReaderYieldsAPrefixForAnOverlongLineAndKeepsDraining()
    {
        var input = new string('x', ShellCommandRunner.MaxLineChars + 100) + "\nafter\n";

        var lines = await ReadAll(input);

        Assert.Equal(2, lines.Count);
        Assert.Equal(ShellCommandRunner.MaxLineChars, lines[0].Length);
        Assert.Equal("after", lines[1]);
    }

    private static async Task<List<string>> ReadAll(string input)
    {
        var lines = new List<string>();
        await foreach (var line in ShellCommandRunner.ReadLinesAsync(
            new StringReader(input), TestContext.Current.CancellationToken))
        {
            lines.Add(line);
        }

        return lines;
    }
}
