using Sancho.Console;
using Sancho.Console.Audio;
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
    public void EmptyRosterResizesWithoutKeyboardOrAudioEvents()
    {
        using var writer = new StringWriter();
        var screen = new TestScreen();
        using var display = new Display([], writer, screen.Measure, OutputMode.Interactive, () => true, showRoster: true);
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [], display, new AudioLevelMonitor());
        display.Start(Help);
        display.AppendEmptyLine("waiting for agent");

        screen.Size = (70, 24);
        orchestrator.RenderStatus();
        Assert.Contains(display.LastFrame, row => row.Contains("Terminal too small"));

        screen.Size = (120, 40);
        orchestrator.RenderStatus();
        Assert.Equal(40, display.LastFrame.Count);
        Assert.Contains(display.LastFrame, row => row.Contains("waiting for agent"));
        var length = writer.GetStringBuilder().Length;
        orchestrator.RenderStatus();
        Assert.Equal(length, writer.GetStringBuilder().Length);
    }

    [Fact]
    public void ResizeRecomputesOnTheNextMonitorTick()
    {
        using var writer = new StringWriter();
        var screen = new TestScreen();
        using var display = Interactive(writer, screen.Measure);

        display.Start(Help);
        display.History.AppendLine("chat line");
        Assert.Equal(24, display.LastFrame.Count);

        screen.Size = (120, 40);
        display.Transcript.SetStatus(
            "transcription: connected", "transcription: connected", Display.HistoryColor.Ok);

        Assert.Equal(40, display.LastFrame.Count);
        Assert.Contains(display.LastFrame, row => row.Contains("chat line"));
    }

    [Fact]
    public void TooSmallKeepsCaptureStateAndRestoresOnEnlarge()
    {
        using var writer = new StringWriter();
        var screen = new TestScreen();
        using var display = Interactive(writer, screen.Measure);

        display.Start(Help);
        display.History.AppendLine("chat-visible");

        screen.Size = (70, 30);
        display.Transcript.SetStatus(
            "transcription: connected", "transcription: connected", Display.HistoryColor.Ok);
        Assert.Contains(display.LastFrame, row => row.Contains("Terminal too small"));

        screen.Size = (120, 40);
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

    [Fact]
    public void ScrollRepaintsTheCueInTheSameFrame()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);

        display.Start(Help);
        for (var i = 0; i < 100; i++)
            display.History.AppendLine($"chat-{i}");
        display.Transcript.SetStatus(
            "transcription: connected", "transcription: connected", Display.HistoryColor.Ok);

        AssertCue(display.LastFrame, older: true, newer: false);

        display.Scroll(ScrollTarget.Chat, ScrollUnit.Line, ScrollDirection.Older);
        AssertCue(display.LastFrame, older: true, newer: true);

        display.Scroll(ScrollTarget.Chat, ScrollUnit.Line, ScrollDirection.Newer);
        AssertCue(display.LastFrame, older: true, newer: false);

        while (display.ChatViewport.HasOlderHidden)
            display.Scroll(ScrollTarget.Chat, ScrollUnit.Page, ScrollDirection.Older);
        AssertCue(display.LastFrame, older: false, newer: true);
    }

    [Fact]
    public void ChatRowsArrivingWhileScrolledUpKeepTheNewerCue()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);

        display.Start(Help);
        for (var i = 0; i < 100; i++)
            display.History.AppendLine($"chat-{i}");
        display.Transcript.SetStatus(
            "transcription: connected", "transcription: connected", Display.HistoryColor.Ok);
        while (display.ChatViewport.HasOlderHidden)
            display.Scroll(ScrollTarget.Chat, ScrollUnit.Page, ScrollDirection.Older);
        var before = display.LastFrame.ToArray();

        display.History.AppendLine("arriving while scrolled up");
        var after = display.LastFrame;

        Assert.DoesNotContain(after, row => row.Contains("arriving while scrolled up"));
        Assert.Contains(after, row => row.Contains("▼ more below"));
        Assert.DoesNotContain(after, row => row.Contains("▲ more above"));

        var statusIndex = after.ToList().FindIndex(row => row.Contains("transcription: connected"));
        for (var i = 0; i < after.Count; i++)
            if (i != statusIndex)
                Assert.Equal(before[i], after[i]);
    }

    [Fact]
    public void CuePresentStatusTickRewritesOnlyTheStatusRow()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);

        display.Start(Help);
        for (var i = 0; i < 100; i++)
            display.History.AppendLine($"chat-{i}");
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
        Assert.Contains("▲ more above", changed[0].row);
        Assert.Contains("▲ more above", tick);
    }

    [Fact]
    public void QueueScrollLeavesTheChatCueAlone()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);

        display.Start(Help);
        for (var i = 0; i < 100; i++)
            display.History.AppendLine($"chat-{i}");
        display.Transcript.Set(
            Enumerable.Range(0, 20).Select(i => new Display.TranscriptLine($"q{i}")).ToArray(),
            currentDelta: null);
        display.Transcript.SetStatus(
            "transcription: connected", "transcription: connected", Display.HistoryColor.Ok);

        var statusBefore = display.LastFrame.Single(row => row.Contains("transcription: connected"));
        display.Scroll(ScrollTarget.Queue, ScrollUnit.Page, ScrollDirection.Older);
        var statusAfter = display.LastFrame.Single(row => row.Contains("transcription: connected"));

        Assert.Equal(statusBefore, statusAfter);
        Assert.Contains("▲ more above", statusAfter);
    }

    [Fact]
    public void PlainOutputNeverShowsTheCue()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = new Display(writer, () => size, OutputMode.Plain);

        display.Start(Help);
        for (var i = 0; i < 200; i++)
            display.History.AppendLine($"chat-{i}");
        display.Transcript.SetStatus(
            "transcription: connected   mic: [▁]", "transcription: connected", Display.HistoryColor.Ok);

        var text = writer.ToString();
        Assert.DoesNotContain("▲", text);
        Assert.DoesNotContain("▼", text);
        Assert.DoesNotContain("more above", text);
        Assert.DoesNotContain("more below", text);
    }

    [Fact]
    public void TypingRewritesOnlyTheInputRowWithoutClearingTheScreen()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);
        display.Start(Help);
        display.History.AppendLine("chat line");
        var before = display.LastFrame.ToArray();

        var mark = writer.ToString().Length;
        display.InputRow.Append('h');
        var after = display.LastFrame;
        var tick = writer.ToString()[mark..];

        Assert.DoesNotContain("\e[2J", tick);
        var changed = before
            .Select((row, index) => (row, index))
            .Where(pair => pair.row != after[pair.index])
            .ToList();
        Assert.Single(changed);
        // The input panel's content row sits between its top and bottom borders.
        Assert.Equal(after.Count - 2, changed[0].index);
        Assert.Contains("❯ h▌", after[changed[0].index]);
    }

    [Fact]
    public void TranscriptionRepaintLeavesTheDraftAndMarkerIntact()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);
        display.Start(Help);
        display.InputRow.Append('h');
        display.InputRow.Append('i');

        display.Transcript.Set(
            [new Display.TranscriptLine("pending speech")], currentDelta: null);

        Assert.Contains("pending speech", display.LastFrame.Single(row => row.Contains("⏳")));
        Assert.Contains("❯ hi▌", display.LastFrame[^2]);
    }

    [Fact]
    public void ResizePreservesTheDraftAndRepaintsIt()
    {
        using var writer = new StringWriter();
        var screen = new TestScreen();
        using var display = Interactive(writer, screen.Measure);
        display.Start(Help);
        display.InputRow.Append('h');
        display.InputRow.Append('i');

        screen.Size = (120, 40);
        display.Transcript.SetStatus("status", "status", Display.HistoryColor.Ok);
        Assert.Contains("❯ hi▌", display.LastFrame[^2]);

        screen.Size = (70, 30);
        display.Transcript.SetStatus("status", "status", Display.HistoryColor.Ok);
        Assert.Contains(display.LastFrame, row => row.Contains("Terminal too small"));
        Assert.DoesNotContain(display.LastFrame, row => row.Contains("❯"));

        screen.Size = (120, 40);
        display.Transcript.SetStatus("status", "status", Display.HistoryColor.Ok);
        Assert.Contains("❯ hi▌", display.LastFrame[^2]);
    }

    [Fact]
    public void RedirectedStdinInputRowIsUnavailable()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = Interactive(writer, () => size);

        display.InputRow.SetAvailable(false);
        display.Start(Help);

        Assert.Contains("⏸ input unavailable", display.LastFrame[^2]);
        Assert.DoesNotContain("❯", display.LastFrame[^2]);
        Assert.DoesNotContain("▌", display.LastFrame[^2]);
    }

    private static void AssertCue(IReadOnlyList<string> frame, bool older, bool newer)
    {
        var status = frame.Single(row => row.Contains("transcription: connected"));
        Assert.Equal(older, status.Contains("▲ more above", StringComparison.Ordinal));
        Assert.Equal(newer, status.Contains("▼ more below", StringComparison.Ordinal));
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
