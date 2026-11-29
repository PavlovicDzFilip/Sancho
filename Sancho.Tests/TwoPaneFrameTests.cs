using Sancho.Console;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Pure frame composition: chat, queue, meters, status, input and the focus cue
/// are laid out from a neutral state, with no terminal. Colours survive for the
/// interactive pane; resize never loses chat, queue or draft.
/// </summary>
public class TwoPaneFrameTests
{
    private static readonly IReadOnlyList<LegendEntry> Legend =
        WorkspaceFrame.ComposeLegend(notes: false, keysAvailable: true);

    private static IReadOnlyList<string> Frame(WorkspaceState state, int width = 120, int height = 40) =>
        WorkspaceFrame.Compose(state, Layout.Compute(width, height, state.Legend.Count));

    private static string Text(IReadOnlyList<string> rows) => string.Join('\n', rows);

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

    [Fact]
    public void ChatRendersGlyphsAndColoursInTheMainPane()
    {
        var state = new WorkspaceState
        {
            Legend = Legend,
            Chat = [new FrameCell("💬 hello", Display.HistoryColor.Claude.Ansi)],
        };

        var text = Text(Frame(state));
        Assert.Contains("💬 hello", text);
        Assert.Contains(Display.HistoryColor.Claude.Ansi, text);
    }

    [Fact]
    public void MeetingLinesKeepMeAndOthersColours()
    {
        var state = new WorkspaceState
        {
            Legend = Legend,
            Chat =
            [
                new FrameCell("💬 Me: hi", Display.HistoryColor.Me.Ansi),
                new FrameCell("💬 Others: yo", Display.HistoryColor.Others.Ansi),
            ],
        };

        var text = Text(Frame(state));
        Assert.Contains(Display.FormatLine("💬 Me: hi", Display.HistoryColor.Me), text);
        Assert.Contains(Display.FormatLine("💬 Others: yo", Display.HistoryColor.Others), text);
    }

    [Fact]
    public void QueuedMessagesRenderInArrivalOrder()
    {
        var state = new WorkspaceState
        {
            Legend = Legend,
            Queue = [new FrameCell("first"), new FrameCell("second")],
        };

        var text = Text(Frame(state));
        Assert.True(
            text.IndexOf("⏳ first", StringComparison.Ordinal) <
            text.IndexOf("⏳ second", StringComparison.Ordinal));
    }

    [Fact]
    public void QueuedOverflowShowsNewestWithMoreCount()
    {
        var state = new WorkspaceState
        {
            Legend = Legend,
            Queue = Enumerable.Range(1, 6).Select(i => new FrameCell($"m{i}")).ToArray(),
        };

        var text = Text(Frame(state));
        Assert.Contains("+3 more", text);
        Assert.Contains("m6", text);
        Assert.DoesNotContain("m1", text);
    }

    [Fact]
    public void QueuedLinesKeepSpeakerColour()
    {
        var state = new WorkspaceState
        {
            Legend = Legend,
            Queue = [new FrameCell("Me: hi", Display.HistoryColor.Me.Ansi)],
        };

        var text = Text(Frame(state));
        Assert.Contains(Display.FormatLine("  ⏳ Me: hi", Display.HistoryColor.Me), text);
    }

    [Fact]
    public void LiveDeltaAndIdleHintOccupyTheQueueStrip()
    {
        var withDelta = Text(Frame(new WorkspaceState { Legend = Legend, Delta = "partial words" }));
        Assert.Contains("▶ partial words", withDelta);

        var withHint = Text(Frame(new WorkspaceState
        {
            Legend = Legend,
            Hint = new FrameCell("start talking", Display.HistoryColor.Dim.Ansi),
        }));
        Assert.Contains("start talking", withHint);
        Assert.DoesNotContain("▶", withHint);
    }

    [Fact]
    public void StatusStripShowsStateAndBothMeters()
    {
        var state = new WorkspaceState
        {
            Legend = Legend,
            Meters = new FrameCell("   me: [▁▂]   others: [▃▄]"),
            Status = new FrameCell("transcription: connected", Display.HistoryColor.Ok.Ansi),
        };

        var text = Text(Frame(state));
        Assert.Contains("me: ", text);
        Assert.Contains("others: ", text);
        Assert.Contains("transcription: connected", text);
    }

    [Fact]
    public void MutedStatusStillShowsOthersMeter()
    {
        var state = new WorkspaceState
        {
            Legend = Legend,
            Meters = new FrameCell("   me: 🔇 muted   others: [▁]"),
        };

        var text = Text(Frame(state));
        Assert.Contains("🔇 muted", text);
        Assert.Contains("others: ", text);
    }

    [Fact]
    public void StatusAndMetersStayVisibleWhileADraftExists()
    {
        var state = new WorkspaceState
        {
            Legend = Legend,
            Meters = new FrameCell("   mic: [▁▂]"),
            Status = new FrameCell("transcription: connected", Display.HistoryColor.Ok.Ansi),
            Draft = "a draft",
        };

        var text = Text(Frame(state));
        Assert.Contains("mic: ", text);
        Assert.Contains("transcription: connected", text);
        Assert.Contains("a draft", text);
    }

    [Fact]
    public void InputShowsPlaceholderWhenEmpty()
    {
        var text = Text(Frame(new WorkspaceState { Legend = Legend }));
        Assert.Contains("Type a message…", text);
    }

    [Fact]
    public void DraftIsDrawnWithATrailingCaret()
    {
        var state = new WorkspaceState { Legend = Legend, Draft = "abc" };

        Assert.Contains("❯ abc▌", Text(Frame(state)));
    }

    [Fact]
    public void LongDraftShowsItsTailAndTheCaretStaysVisible()
    {
        var pane = Assert.IsType<PaneLayout>(Layout.Compute(120, 40, Legend.Count));
        var state = new WorkspaceState
        {
            Legend = Legend,
            Draft = "HEAD" + new string('x', 200) + "TAIL",
        };

        var inputRow = WorkspaceFrame.Compose(state, pane)[pane.Input.Top][pane.Input.Left..];

        Assert.True(inputRow.Length <= pane.Input.Width,
            $"input row is {inputRow.Length} wide, pane is {pane.Input.Width}");
        Assert.EndsWith("▌", inputRow);
        Assert.Contains("TAIL", inputRow);
        Assert.DoesNotContain("HEAD", inputRow);
    }

    [Fact]
    public void UnavailableInputShowsTheNoticeAndKeepsTheDraft()
    {
        var state = new WorkspaceState
        {
            Legend = Legend,
            InputAvailable = false,
            Draft = "abc",
        };

        var text = Text(Frame(state));
        Assert.Contains("⏸ input unavailable", text);
        Assert.Contains("abc", text);
        Assert.DoesNotContain("❯", text);
        Assert.DoesNotContain("Type a message…", text);
    }

    [Fact]
    public void DraftSurvivesUnrelatedRedraw()
    {
        using var display = new Display(TextWriter.Null, () => (120, 40), interactive: true);
        display.Input.SetDraft("keep me");

        display.History.AppendLine("chat line one");
        display.History.AppendLine("chat line two");

        var text = Text(display.ComposeCurrentFrame());
        Assert.Contains("keep me", text);
        Assert.Contains("chat line one", text);
        Assert.Contains("chat line two", text);
    }

    [Fact]
    public void ChatOverflowDropsOldest()
    {
        using var display = new Display(TextWriter.Null, () => (80, 24), interactive: true);
        for (var i = 0; i < Display.ChatCapacity + 10; i++)
            display.History.AppendLine($"line-{i}");

        Assert.Equal(Display.ChatCapacity, display.ChatLineCount);
        var chat = display.CurrentState.Chat;
        Assert.Equal("line-10", chat[0].Text);
        Assert.Equal($"line-{Display.ChatCapacity + 9}", chat[^1].Text);
    }

    [Fact]
    public void ResizePreservesChatQueueAndDraft()
    {
        var width = 120;
        var height = 40;
        using var display = new Display(TextWriter.Null, () => (width, height), interactive: true);
        display.History.AppendLine("persisted chat");
        display.Transcript.Set(
            [new Display.TranscriptLine("queued one")], currentDelta: null);
        display.Input.SetDraft("persisted draft");

        Assert.Contains("persisted chat", Text(display.ComposeCurrentFrame()));

        width = 70;
        height = 30;
        Assert.Contains("Terminal too small", Text(display.ComposeCurrentFrame()));

        width = 120;
        height = 40;
        var restored = Text(display.ComposeCurrentFrame());
        Assert.Contains("persisted chat", restored);
        Assert.Contains("⏳ queued one", restored);
        Assert.Contains("persisted draft", restored);
    }

    [Fact]
    public void RepaintAcrossResizeClearsAndRedrawsTheRestoredFrameOnce()
    {
        var width = 120;
        var height = 40;
        var writer = new StringWriter();
        using var display = new Display(writer, () => (width, height), interactive: true);
        display.Start(WorkspaceFrame.ComposeLegend(notes: false, keysAvailable: true));
        display.History.AppendLine("persisted chat");
        display.Transcript.Set([new Display.TranscriptLine("queued one")], currentDelta: null);
        display.Input.SetDraft("persisted draft");

        // Drive the real Repaint (not just ComposeRows) through a size change.
        width = 70;
        height = 30;
        display.Transcript.SetStatus("transcription: connected", Display.HistoryColor.Ok);
        Assert.Contains("Terminal too small", writer.ToString());

        var beforeRestore = writer.ToString().Length;
        width = 120;
        height = 40;
        display.Transcript.SetStatus("transcription: connected", Display.HistoryColor.Ok);

        var restored = writer.ToString()[beforeRestore..];
        Assert.StartsWith("\e[2J", restored); // the size change clears before redrawing
        Assert.Equal(1, Count(restored, "persisted chat"));
        Assert.Equal(1, Count(restored, "⏳ queued one"));
        Assert.Equal(1, Count(restored, "persisted draft"));
    }

    [Fact]
    public void TooSmallNoticeReplacesPanes()
    {
        var rows = WorkspaceFrame.Compose(
            new WorkspaceState { Legend = Legend },
            Layout.Compute(70, 30, Legend.Count));

        var text = Text(rows);
        Assert.Contains("Terminal too small", text);
        Assert.DoesNotContain("│", text);
    }

    [Fact]
    public void SidebarBodyIsEmpty()
    {
        var pane = Assert.IsType<PaneLayout>(Layout.Compute(80, 24, Legend.Count));
        var rows = WorkspaceFrame.Compose(new WorkspaceState { Legend = Legend }, pane);

        for (var row = 0; row < pane.Legend.Top; row++)
        {
            var sidebar = rows[row][..pane.Sidebar.Width];
            Assert.True(string.IsNullOrWhiteSpace(sidebar), $"sidebar body row {row} is not empty");
        }
    }

    [Fact]
    public void FocusIsVisibleInTheStatusRow()
    {
        using var display = new Display(TextWriter.Null, () => (120, 40), interactive: true);

        Assert.Contains("focus: input", Text(display.ComposeCurrentFrame()));

        display.CycleFocus();
        Assert.Contains("focus: sidebar", Text(display.ComposeCurrentFrame()));

        display.CycleFocus();
        Assert.Contains("focus: chat", Text(display.ComposeCurrentFrame()));
    }

    [Fact]
    public void LegendFitsAtMinimumSize()
    {
        var pane = Assert.IsType<PaneLayout>(Layout.Compute(80, 24, Legend.Count));
        var legend = WorkspaceFrame.ComposeLegend(notes: false, keysAvailable: true);

        Assert.All(legend, entry =>
            Assert.True(entry.Text.Length <= pane.Sidebar.Width,
                $"legend line '{entry.Text}' is wider than the sidebar"));
    }
}
