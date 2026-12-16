using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Shell;

namespace Sancho.Tests;

public class ShellCommandRunnerTests
{
    [Fact]
    public async Task RunAsync_TwoLinesThenExit3_ReturnsTheOutputAndExitCode()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var streamed = new List<string>();

        var result = await NewRunner().RunAsync("Write-Output one; Write-Output two; exit 3", temporary.Path, CollectLines(streamed), cancellation.Token);

        Assert.Equal("one\ntwo", result.Output);
        Assert.Equal(3, result.ExitCode);
        Assert.Equal(0, result.LinesCut);
        Assert.Equal(new[] { "one", "two" }, streamed);
    }

    [Fact]
    public async Task RunAsync_GetLocation_RunsInTheGivenDirectory()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var result = await NewRunner().RunAsync("(Get-Location).Path", temporary.Path, _ => { }, cancellation.Token);

        Assert.Equal(temporary.Path, result.Output);
    }

    [Fact]
    public async Task RunAsync_StandardError_IsInTheOutput()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var result = await NewRunner().RunAsync("[Console]::Error.WriteLine('oops')", temporary.Path, _ => { }, cancellation.Token);

        Assert.Equal("oops", result.Output);
    }

    [Fact]
    public async Task RunAsync_DoubleQuotes_ReachPowerShell()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var result = await NewRunner().RunAsync("Write-Output \"a  b\"", temporary.Path, _ => { }, cancellation.Token);

        Assert.Equal("a  b", result.Output);
    }

    [Fact]
    public async Task RunAsync_600Lines_KeepsTheFirst500AndCountsTheRest()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var streamed = new List<string>();

        var result = await NewRunner().RunAsync("1..600 | ForEach-Object { \"line $_\" }", temporary.Path, CollectLines(streamed), cancellation.Token);

        var kept = result.Output.Split('\n');
        Assert.Equal(500, kept.Length);
        Assert.Equal("line 500", kept[^1]);
        Assert.Equal(100, result.LinesCut);
        Assert.Equal(500, streamed.Count);
    }

    [Fact]
    public async Task RunAsync_100LinesOf1000Characters_KeepsAtMost64Kilobytes()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var streamed = new List<string>();

        var result = await NewRunner().RunAsync("1..100 | ForEach-Object { 'x' * 1000 }", temporary.Path, CollectLines(streamed), cancellation.Token);

        Assert.Equal(65, result.Output.Split('\n').Length);
        Assert.Equal(35, result.LinesCut);
        Assert.Equal(65, streamed.Count);
        Assert.True(Encoding.UTF8.GetByteCount(result.Output) <= ShellCommandRunner.MaxBytes);
    }

    [Fact]
    public async Task RunAsync_Cancelled_KillsTheProcessTree()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var childId = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        const string command =
            "$child = Start-Process -FilePath ping.exe -ArgumentList '-n','30','127.0.0.1' -NoNewWindow -PassThru; " +
            "Write-Output \"child $($child.Id)\"; Wait-Process -Id $child.Id";
        Process? child = null;
        try
        {
            var run = NewRunner().RunAsync(command, temporary.Path, line =>
            {
                if (line.StartsWith("child ", StringComparison.Ordinal) && int.TryParse(line["child ".Length..], out var id))
                {
                    childId.TrySetResult(id);
                }
            }, cancellation.Token);

            child = Process.GetProcessById(await childId.Task.WaitAsync(cancellation.Token));
            cancellation.Cancel();
            var result = await run;

            Assert.Null(result.ExitCode);
            Assert.True(child.WaitForExit(10_000));
        }
        finally
        {
            cancellation.Cancel();
            if (child is not null)
            {
                if (!child.HasExited)
                {
                    child.Kill();
                }

                child.Dispose();
            }
        }
    }

    [Fact]
    public async Task RunAsync_ProgramStartedInTheBackground_FinishesSoonAfterPowerShellExits()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var childId = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        const string command =
            "$child = Start-Process -FilePath ping.exe -ArgumentList '-n','30','127.0.0.1' -NoNewWindow -PassThru; " +
            "Write-Output \"child $($child.Id)\"";
        Process? child = null;
        try
        {
            var run = NewRunner().RunAsync(command, temporary.Path, line =>
            {
                if (line.StartsWith("child ", StringComparison.Ordinal) && int.TryParse(line["child ".Length..], out var id))
                {
                    childId.TrySetResult(id);
                }
            }, cancellation.Token);

            child = Process.GetProcessById(await childId.Task.WaitAsync(cancellation.Token));
            var result = await run.WaitAsync(TimeSpan.FromSeconds(10), cancellation.Token);

            Assert.Equal(0, result.ExitCode);
            Assert.Contains($"child {child.Id}", result.Output);
        }
        finally
        {
            cancellation.Cancel();
            if (child is not null)
            {
                if (!child.HasExited)
                {
                    child.Kill();
                }

                child.Dispose();
            }
        }
    }

    [Fact]
    public async Task RunAsync_EscapesTabsAndTrailingSpaces_AreCleanedUp()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        const string command =
            "Write-Output \"$([char]27)[31mred$([char]27)[0m\"; Write-Output \"a`tb\"; Write-Output 'x   '";

        var result = await NewRunner().RunAsync(command, temporary.Path, _ => { }, cancellation.Token);

        Assert.Equal("red\na    b\nx", result.Output);
    }

    [Fact]
    public async Task RunAsync_CarriageReturnProgress_KeepsTheLastState()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));

        var result = await NewRunner().RunAsync("[Console]::Out.Write(\"50%`r100%`n\")", temporary.Path, _ => { }, cancellation.Token);

        Assert.Equal("100%", result.Output);
    }

    private static ShellCommandRunner NewRunner() => new(NullLogger<ShellCommandRunner>.Instance);

    private static Action<string> CollectLines(List<string> lines) => line =>
    {
        lock (lines)
        {
            lines.Add(line);
        }
    };
}
