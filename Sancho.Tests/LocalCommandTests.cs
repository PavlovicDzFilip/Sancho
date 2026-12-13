using Sancho.Console;
using Sancho.Console.LocalCommands;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// One local command's chat presentation: a dim echo, sanitised and capped
/// output, and an optional exit or start-failure line. The runner is faked so no
/// host shell is started.
/// </summary>
public class LocalCommandTests
{
    [Fact]
    public async Task EchoesThePrefixAndTrimmedPayloadOnceThenEachOutputLine()
    {
        var display = PlainDisplay();
        var runner = new FakeLocalCommandRunner
        {
            Lines = ["first", "second"],
            Result = new LocalCommandResult.Completed(0),
        };

        // The orchestrator hands over the already-trimmed payload.
        await new LocalCommand(runner, display, display.SelectedAgentId).RunAsync("echo hi", "/work", TestContext.Current.CancellationToken);

        Assert.Equal(["!echo hi", "first", "second"], Lines(display));
        Assert.Equal("echo hi", runner.Command);
        Assert.Equal("/work", runner.WorkingDirectory);
    }

    [Fact]
    public async Task ZeroExitAddsNoStatusLine()
    {
        var display = PlainDisplay();
        var runner = new FakeLocalCommandRunner { Result = new LocalCommandResult.Completed(0) };

        await new LocalCommand(runner, display, display.SelectedAgentId).RunAsync("true", "/work", TestContext.Current.CancellationToken);

        Assert.DoesNotContain(Lines(display), line => line.StartsWith("↳ exit"));
    }

    [Fact]
    public async Task NonZeroExitAddsOneDimExitLine()
    {
        var display = PlainDisplay();
        var runner = new FakeLocalCommandRunner { Result = new LocalCommandResult.Completed(7) };

        await new LocalCommand(runner, display, display.SelectedAgentId).RunAsync("false", "/work", TestContext.Current.CancellationToken);

        var last = display.History.Snapshot()[^1];
        Assert.Equal("↳ exit 7", last.Text);
        Assert.Equal(Display.HistoryColor.Dim.Ansi, last.Ansi);
    }

    [Fact]
    public async Task StartFailureAddsOneWarningAndReturns()
    {
        var display = PlainDisplay();
        var runner = new FakeLocalCommandRunner { Result = new LocalCommandResult.FailedToStart("spawn failed") };

        await new LocalCommand(runner, display, display.SelectedAgentId).RunAsync("oops", "/work", TestContext.Current.CancellationToken);

        Assert.Equal(["!oops", "⚠ Could not start command: spawn failed"], Lines(display));
    }

    [Fact]
    public async Task EscapeAndControlBytesNeverReachTheDisplayAndTabsExpand()
    {
        var display = PlainDisplay();
        var runner = new FakeLocalCommandRunner
        {
            Lines = ["\e[31mred\e[0m\tX\r\u0001Y\e]0;title\aZ\e7W"],
        };

        await new LocalCommand(runner, display, display.SelectedAgentId).RunAsync("colors", "/work", TestContext.Current.CancellationToken);

        Assert.Equal(["!colors", "red    XYZW"], Lines(display));
        Assert.DoesNotContain(Lines(display), line => line.Contains('\e'));
    }

    [Fact]
    public async Task TheLinePastTheLineCapIsReplacedByOneTruncationLine()
    {
        var display = PlainDisplay();
        var runner = new FakeLocalCommandRunner
        {
            Lines = Enumerable.Range(0, LocalCommand.MaxLines + 1).Select(index => $"line{index}").ToArray(),
        };

        await new LocalCommand(runner, display, display.SelectedAgentId).RunAsync("many", "/work", TestContext.Current.CancellationToken);

        var lines = Lines(display);
        Assert.Contains("line499", lines);
        Assert.DoesNotContain("line500", lines);
        Assert.Equal(1, lines.Count(line => line == "↳ output truncated"));
    }

    [Fact]
    public async Task OutputOverTheByteCapIsReplacedByOneTruncationLine()
    {
        var display = PlainDisplay();
        var runner = new FakeLocalCommandRunner
        {
            Lines = [new string('a', LocalCommand.MaxBytes + 1)],
        };

        await new LocalCommand(runner, display, display.SelectedAgentId).RunAsync("huge", "/work", TestContext.Current.CancellationToken);

        Assert.Equal(["!huge", "↳ output truncated"], Lines(display));
    }

    [Fact]
    public async Task SingleLineOfExactlyTheByteCapStillRenders()
    {
        var display = PlainDisplay();
        // ASCII content: one UTF-8 byte per character.
        var line = new string('a', LocalCommand.MaxBytes);
        var runner = new FakeLocalCommandRunner { Lines = [line] };

        await new LocalCommand(runner, display, display.SelectedAgentId).RunAsync("exact", "/work", TestContext.Current.CancellationToken);

        var lines = Lines(display);
        Assert.Equal(["!exact", line], lines);
        Assert.DoesNotContain("↳ output truncated", lines);
    }

    [Fact]
    public async Task CancellationRendersNothingAfterTheCancelAndNoExitLine()
    {
        var display = PlainDisplay();
        using var cts = new CancellationTokenSource();
        var runner = new BlockingLocalCommandRunner();

        var run = new LocalCommand(runner, display, display.SelectedAgentId).RunAsync("sleep", "/work", cts.Token);
        await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        cts.Cancel();
        await run;

        Assert.Equal(["!sleep", "before"], Lines(display));
        Assert.DoesNotContain(Lines(display), line => line.StartsWith("↳ exit"));
    }

    [Fact]
    public void ResultUnionCasesAreExactlyThePresentedSet()
        => ClosedUnionAssertions.AssertCases<LocalCommandResult>(
            "Cancelled", "Completed", "FailedToStart");

    private static Display PlainDisplay()
        => new(new StringWriter(), () => (80, 24), OutputMode.Plain, () => false);

    private static string[] Lines(Display display)
        => display.History.Snapshot().Select(line => line.Text).ToArray();
}
