using Sancho.Console;
using Sancho.Console.Input;
using Xunit;

namespace Sancho.Tests;

public class TypedInputTests
{
    private static ConsoleKeyInfo Code(char value) => new(value, ConsoleKey.NoName, false, false, false);
    private static readonly ConsoleKeyInfo Enter = new('\r', ConsoleKey.Enter, false, false, false);
    private static readonly ConsoleKeyInfo Escape = new('\u001b', ConsoleKey.Escape, false, false, false);
    private static readonly ConsoleKeyInfo Backspace = new('\b', ConsoleKey.Backspace, false, false, false);
    private static readonly ConsoleKeyInfo ControlC = new('\u0003', ConsoleKey.C, false, false, true);
    private static readonly ConsoleKeyInfo Up = new('\0', ConsoleKey.UpArrow, false, false, false);
    private static readonly ConsoleKeyInfo Home = new('\0', ConsoleKey.Home, false, false, false);
    private static readonly ConsoleKeyInfo Delete = new('\0', ConsoleKey.Delete, false, false, false);
    private static readonly ConsoleKeyInfo F1 = new('\0', ConsoleKey.F1, false, false, false);
    private static readonly ConsoleKeyInfo Tab = new('\t', ConsoleKey.Tab, false, false, false);
    private static readonly ConsoleKeyInfo PastedNewline = new('\n', ConsoleKey.NoName, false, false, false);

    private static void Type(TypedInputController controller, string text)
    {
        foreach (var c in text)
            controller.Feed(Code(c), out _);
    }

    [Fact]
    public void BackspaceEditsAndEnterSendsResultingText()
    {
        var controller = new TypedInputController();

        // Backspace on an empty draft is a no-op.
        Assert.Equal(TypedKeyOutcome.Edited, controller.Feed(Backspace, out _));
        Assert.Equal("", controller.Draft);

        Type(controller, "abc");
        controller.Feed(Backspace, out _);
        controller.Feed(Code('d'), out _);

        // Backspace removes the last character ('c'), so the result is "abd".
        // (The spec's AC2 example says "abcd", which contradicts its own
        // "Backspace removes the last character" rule; the rule wins.)
        Assert.Equal(
            TypedKeyOutcome.Committed,
            controller.Feed(Enter, out var committed));
        Assert.Equal("abd", committed);
        Assert.Equal("", controller.Draft);
    }

    [Fact]
    public void EscapeDiscardsDraftAndNextCommitSendsOnlyKeptText()
    {
        var controller = new TypedInputController();
        Type(controller, "discard me");

        Assert.Equal(TypedKeyOutcome.Edited, controller.Feed(Escape, out var discarded));
        Assert.Null(discarded);
        Assert.Equal("", controller.Draft);

        // Esc with no draft does nothing.
        Assert.Equal(TypedKeyOutcome.Edited, controller.Feed(Escape, out _));
        Assert.Equal("", controller.Draft);

        Type(controller, "kept");
        Assert.Equal(
            TypedKeyOutcome.Committed,
            controller.Feed(Enter, out var committed));
        Assert.Equal("kept", committed);
    }

    [Fact]
    public void EmptyAndWhitespaceCommitsSendNothing()
    {
        var controller = new TypedInputController();

        Assert.Equal(TypedKeyOutcome.Edited, controller.Feed(Enter, out var committed));
        Assert.Null(committed);
        Assert.Equal("", controller.Draft);

        Type(controller, "   ");
        Assert.Equal(TypedKeyOutcome.Edited, controller.Feed(Enter, out committed));
        Assert.Null(committed);
        Assert.Equal("", controller.Draft);
    }

    [Fact]
    public void CommitTrimsSurroundingWhitespace()
    {
        var controller = new TypedInputController();
        Type(controller, "  hello  ");

        Assert.Equal(
            TypedKeyOutcome.Committed,
            controller.Feed(Enter, out var committed));
        Assert.Equal("hello", committed);
    }

    [Fact]
    public void PunctuationOnlyDraftIsCommitted()
    {
        var controller = new TypedInputController();
        Type(controller, "?!");

        Assert.Equal(
            TypedKeyOutcome.Committed,
            controller.Feed(Enter, out var committed));
        Assert.Equal("?!", committed);
    }

    [Fact]
    public void PastedNewlineCommitsTheCurrentLine()
    {
        var controller = new TypedInputController();
        Type(controller, "pasted");

        Assert.Equal(
            TypedKeyOutcome.Committed,
            controller.Feed(PastedNewline, out var committed));
        Assert.Equal("pasted", committed);
        Assert.Equal("", controller.Draft);
    }

    [Fact]
    public void ArrowsHomeEndDeleteFunctionKeysAndTabLeaveDraftUnchanged()
    {
        var controller = new TypedInputController();
        Type(controller, "a");

        foreach (var key in new[] { Up, Home, Delete, F1, Tab })
        {
            Assert.Equal(TypedKeyOutcome.Ignored, controller.Feed(key, out var committed));
            Assert.Null(committed);
        }

        Assert.Equal("a", controller.Draft);
    }

    [Fact]
    public void ControlCDiscardsDraftAndQuits()
    {
        var controller = new TypedInputController();
        Type(controller, "abc");

        Assert.Equal(TypedKeyOutcome.Quit, controller.Feed(ControlC, out var committed));
        Assert.Null(committed);
    }

    [Fact]
    public void EmptyDraftProducesNoDraftRowAndTheHintIsRendered()
    {
        const string hint = "🎤 Start talking…";
        var none = Array.Empty<Display.TranscriptPanel.Line>();

        var emptyDraft = Display.TranscriptPanel.BuildContentLines(
            none, null, hint, Display.HistoryColor.Dim,
            new Display.TranscriptPanel.Line("", Display.HistoryColor.User), width: 200);
        Assert.DoesNotContain(emptyDraft, line => line.Contains('⌨'));
        Assert.Contains(emptyDraft, line => line.Contains(hint));

        var noDraft = Display.TranscriptPanel.BuildContentLines(
            none, null, hint, Display.HistoryColor.Dim, draft: null, width: 200);
        Assert.DoesNotContain(noDraft, line => line.Contains('⌨'));
        Assert.Contains(noDraft, line => line.Contains(hint));

        var activeDraft = Display.TranscriptPanel.BuildContentLines(
            none, null, hint, Display.HistoryColor.Dim,
            new Display.TranscriptPanel.Line("hello", Display.HistoryColor.User), width: 200);
        Assert.Contains(activeDraft, line => line.Contains("⌨ hello"));
        Assert.DoesNotContain(activeDraft, line => line.Contains(hint));
    }
}
