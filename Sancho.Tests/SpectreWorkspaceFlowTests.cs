using Sancho.Console;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The interactive display flow as the user sees it: meter ticks touch only the
/// status row, scrolling moves one pane, resize and too-small terminals keep
/// state, and shutdown restores the screen and says goodbye once.
/// </summary>
public class SpectreWorkspaceFlowTests
{
    private static readonly IReadOnlyList<string> Help =
        WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true);

    private static Display Interactive(
        TextWriter writer, Func<(int Width, int Height)> size, Func<bool>? ansi = null)
        => new(writer, size, OutputMode.Interactive, ansi ?? (() => true));

    [Fact]
    public void MeterTicksRewriteOnlyTheStatusRowWithoutClearingChat()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);

        display.Start(Help);
        display.History.AppendLine("chat line");
        display.Transcript.SetStatus(
            "transcription: connected   mic: [▁]", "transcription: connected", Display.HistoryColor.Ok);
        var before = display.LastFrame.ToArray();

        var mark = writer.ToString().Length;
        display.Transcript.SetStatus(
            "transcription: connected   mic: [▃]", "transcription: connected", Display.HistoryColor.Ok);
        var after = display.LastFrame;
        var tick = writer.ToString()[mark..];

        Assert.DoesNotContain("\e[2J", tick);
        var changed = before
            .Select((row, index) => (row, index))
            .Where(pair => pair.row != after[pair.index])
            .ToList();
        Assert.Single(changed);
        Assert.Contains("transcription", changed[0].row);
    }

    [Fact]
    public void ScrollCommandsMoveTheTargetPaneWithoutTogglingMute()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);

        display.Start(Help);
        for (var i = 0; i < 100; i++)
            display.History.AppendLine($"chat-{i}");
        display.Transcript.SetStatus(
            "transcription: connected", "transcription: connected", Display.HistoryColor.Ok);
        var before = display.LastFrame.ToArray();

        display.Scroll(ScrollTarget.Chat, ScrollUnit.Page, ScrollDirection.Older);
        var after = display.LastFrame;

        Assert.NotEqual(before, after);
        Assert.False(display.ChatViewport.Following);
        Assert.Contains(after, row => row.Contains("transcription: connected"));
        Assert.DoesNotContain(after, row => row.Contains("🔇"));
    }

    [Fact]
    public void QueueScrollReachesOlderQueuedRows()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);

        display.Start(Help);
        display.Transcript.Set(
            Enumerable.Range(0, 20).Select(i => new Display.TranscriptLine($"q{i}")).ToArray(),
            currentDelta: null);

        var reachedOldest = false;
        for (var page = 0; page < 6; page++)
        {
            if (display.LastFrame.Any(row => row.Contains("q0")))
                reachedOldest = true;
            display.Scroll(ScrollTarget.Queue, ScrollUnit.Page, ScrollDirection.Older);
        }

        Assert.True(reachedOldest);
    }

    [Fact]
    public void ResizeRecomputesOnTheNextMonitorTick()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);

        display.Start(Help);
        display.History.AppendLine("chat line");
        Assert.Equal(24, display.LastFrame.Count);

        size = (120, 40);
        display.Transcript.SetStatus(
            "transcription: connected", "transcription: connected", Display.HistoryColor.Ok);

        Assert.Equal(40, display.LastFrame.Count);
        Assert.Contains(display.LastFrame, row => row.Contains("chat line"));
    }

    [Fact]
    public void TooSmallKeepsCaptureStateAndRestoresOnEnlarge()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);

        display.Start(Help);
        display.History.AppendLine("chat-visible");

        size = (70, 30);
        display.Transcript.SetStatus(
            "transcription: connected", "transcription: connected", Display.HistoryColor.Ok);
        Assert.Contains(display.LastFrame, row => row.Contains("Terminal too small"));

        size = (120, 40);
        display.Transcript.SetStatus(
            "transcription: connected", "transcription: connected", Display.HistoryColor.Ok);
        Assert.Contains(display.LastFrame, row => row.Contains("chat-visible"));
        Assert.DoesNotContain(display.LastFrame, row => row.Contains("Terminal too small"));
    }

    [Fact]
    public void EveryEraseMovesTheCursorToTheRowFirst()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);

        display.Start(Help);
        display.History.AppendLine("chat line");

        var mark = writer.ToString().Length;
        display.Transcript.SetStatus(
            "transcription: connected", "transcription: connected", Display.HistoryColor.Ok);
        var repaint = writer.ToString()[mark..];

        var erases = 0;
        for (var i = repaint.IndexOf("\e[K", StringComparison.Ordinal);
             i >= 0;
             i = repaint.IndexOf("\e[K", i + 1, StringComparison.Ordinal))
        {
            erases++;
            Assert.Matches(@"\e\[\d+;1H\z", repaint[..i]);
        }

        Assert.True(erases > 0);
    }

    [Fact]
    public void CompleteRestoresScreenAndAnnouncesDoneOnce()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);

        display.Start(Help);
        display.History.AppendLine("chat");
        display.Complete();
        display.Complete();

        var text = writer.ToString();
        Assert.Contains("\e[?1049l", text);
        Assert.Contains("\e[?25h", text);
        Assert.Equal(1, Count(text, "✅ Done."));
    }

    [Fact]
    public void SecondCompleteOrDisposeAddsNothing()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        var display = Interactive(writer, () => size);

        display.Start(Help);
        display.Complete();
        var length = writer.ToString().Length;

        display.Complete();
        display.Dispose();

        Assert.Equal(length, writer.ToString().Length);
    }

    [Fact]
    public void NonAnsiTerminalDegradesToPlainWithoutCrashing()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size, ansi: () => false);

        display.History.AppendLine("before");
        display.Start(Help);
        display.History.AppendLine("after");

        var text = writer.ToString();
        Assert.True(display.IsPlain);
        Assert.Contains("before", text);
        Assert.Contains("after", text);
        Assert.False(text.Contains('\e'), text);
    }

    [Fact]
    public void PreFrameDegradeReplaysRetainedHelpAndChatOnce()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size, ansi: () => false);

        display.History.AppendLine("retained chat");
        display.Start(Help);

        var text = writer.ToString();
        Assert.Equal(1, Count(text, "retained chat"));
        Assert.Equal(1, Count(text, "Sancho"));
    }

    [Fact]
    public void MidFrameFailureSwitchesToPlainWithoutReplayingEmittedLines()
    {
        var writer = new FlakyWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);

        display.Start(Help);
        display.History.AppendLine("first");
        writer.Fail = true;
        display.History.AppendLine("second");
        writer.Fail = false;
        display.History.AppendLine("third");

        var text = writer.ToString();
        Assert.True(display.IsPlain);
        Assert.Equal(1, Count(text, "first"));
        Assert.DoesNotContain("second", text);
        Assert.Contains("third", text);
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }

    private sealed class FlakyWriter : StringWriter
    {
        public bool Fail { get; set; }

        public override void Write(string? value)
        {
            if (Fail)
                throw new IOException("simulated terminal write failure");
            base.Write(value);
        }

        public override void Write(char value)
        {
            if (Fail)
                throw new IOException("simulated terminal write failure");
            base.Write(value);
        }
    }
}
