using Sancho.History;

namespace Sancho.Tests;

public class HistoryViewTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 16, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Lines_ToolCallStartedAndFinished_IsOneLineEndingInCheckOrCross()
    {
        var lines = HistoryView.Lines(
        [
            new ToolCallStarted(Start, "t1", "Bash", "ls"),
            new ToolCallFinished(Start, "t1", true),
            new ToolCallStarted(Start, "t2", "Read", "a.txt"),
            new ToolCallFinished(Start, "t2", false),
        ]);

        (string, HistoryLineStyle)[] expected =
        [
            ("⚙ Bash  ls ✓", HistoryLineStyle.Dim),
            ("⚙ Read  a.txt ✗", HistoryLineStyle.Dim),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_ToolCallWithoutFinish_EndsInEllipsis()
    {
        var lines = HistoryView.Lines([new ToolCallStarted(Start, "t3", "Grep", "")]);

        (string, HistoryLineStyle)[] expected = [("⚙ Grep …", HistoryLineStyle.Dim)];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_AnswerThatIsOnlyADot_IsHidden()
    {
        var lines = HistoryView.Lines([new AgentAnswered(Start, "."), new AgentAnswered(Start, " .\n")]);

        Assert.Empty(lines);
    }

    [Fact]
    public void Lines_FailedTurn_ShowsItsErrorInErrorStyle()
    {
        var lines = HistoryView.Lines(
        [
            new TurnStarted(Start, [new Message(MessageLabel.Others, "yes")]),
            new TurnEnded(Start, TurnOutcome.Failed, "Login expired."),
        ]);

        (string, HistoryLineStyle)[] expected =
        [
            ("Others: yes", HistoryLineStyle.Others),
            ("Login expired.", HistoryLineStyle.Error),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_FailedTurnWithoutAnError_SaysTurnFailed()
    {
        var lines = HistoryView.Lines([new TurnEnded(Start, TurnOutcome.Failed, null)]);

        (string, HistoryLineStyle)[] expected = [("Turn failed", HistoryLineStyle.Error)];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_InterruptedTurn_ShowsInterrupted()
    {
        var lines = HistoryView.Lines(
        [
            new TurnStarted(Start, [new Message(MessageLabel.Me, "hi")]),
            new TurnEnded(Start, TurnOutcome.Interrupted, null),
        ]);

        (string, HistoryLineStyle)[] expected =
        [
            ("Me: hi", HistoryLineStyle.Me),
            ("(interrupted)", HistoryLineStyle.Dim),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_CompletedTurn_AddsNoLine()
    {
        var lines = HistoryView.Lines(
        [
            new TurnStarted(Start, [new Message(MessageLabel.Me, "hi")]),
            new AgentAnswered(Start, "Hello."),
            new TurnEnded(Start, TurnOutcome.Completed, null),
        ]);

        (string, HistoryLineStyle)[] expected =
        [
            ("Me: hi", HistoryLineStyle.Me),
            ("Hello.", HistoryLineStyle.Agent),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_MultiLineAnswer_IsAgentStyledOnEveryLine()
    {
        var lines = HistoryView.Lines([new AgentAnswered(Start, "First line.\nSecond line.")]);

        (string, HistoryLineStyle)[] expected =
        [
            ("First line.", HistoryLineStyle.Agent),
            ("Second line.", HistoryLineStyle.Agent),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_TurnMessages_LabelsEachOneAndKeepsItOnOneLine()
    {
        var turn = new TurnStarted(Start,
        [
            new Message(MessageLabel.Me, "a"),
            new Message(MessageLabel.Others, "b"),
            new Message(MessageLabel.Typed, "c\r\nd"),
        ]);

        var lines = HistoryView.Lines([turn]);

        (string, HistoryLineStyle)[] expected =
        [
            ("Me: a", HistoryLineStyle.Me),
            ("Others: b", HistoryLineStyle.Others),
            ("Me (typed): c d", HistoryLineStyle.Me),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_ShellCommandFollowedByTurn_SeparatesTheBlocksWithABlankLine()
    {
        var lines = HistoryView.Lines(
        [
            new ShellCommandRan(Start, "dir", "", 0, 0),
            new TurnStarted(Start, [new Message(MessageLabel.Me, "hello")]),
        ]);

        (string, HistoryLineStyle)[] expected =
        [
            ("! dir", HistoryLineStyle.Normal),
            ("", HistoryLineStyle.Normal),
            ("Me: hello", HistoryLineStyle.Me),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_ShellCommandExitingWithANonZeroCode_ShowsTheExitCode()
    {
        var lines = HistoryView.Lines([new ShellCommandRan(Start, "exit 3", "", 3, 0)]);

        (string, HistoryLineStyle)[] expected =
        [
            ("! exit 3", HistoryLineStyle.Normal),
            ("exit 3", HistoryLineStyle.Dim),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_ShellCommandOutput_DropsBlankLinesAtTheEdgesOnly()
    {
        var lines = HistoryView.Lines([new ShellCommandRan(Start, "dir", "\n\n    Directory: C:\\x\n\nMode  Name\n\n\n", 0, 0)]);

        (string, HistoryLineStyle)[] expected =
        [
            ("! dir", HistoryLineStyle.Normal),
            ("    Directory: C:\\x", HistoryLineStyle.Normal),
            ("", HistoryLineStyle.Normal),
            ("Mode  Name", HistoryLineStyle.Normal),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_ShellCommandStoppedBeforeItExited_ShowsInterrupted()
    {
        var lines = HistoryView.Lines([new ShellCommandRan(Start, "ping -n 30 127.0.0.1", "Reply from 127.0.0.1", null, 0)]);

        (string, HistoryLineStyle)[] expected =
        [
            ("! ping -n 30 127.0.0.1", HistoryLineStyle.Normal),
            ("Reply from 127.0.0.1", HistoryLineStyle.Normal),
            ("(interrupted)", HistoryLineStyle.Dim),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_ShellCommandWithOneLineCut_SaysOneMoreLineCut()
    {
        var lines = HistoryView.Lines([new ShellCommandRan(Start, "type big.txt", "first", 0, 1)]);

        (string, HistoryLineStyle)[] expected =
        [
            ("! type big.txt", HistoryLineStyle.Normal),
            ("first", HistoryLineStyle.Normal),
            ("(1 more line cut)", HistoryLineStyle.Dim),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_ShellCommandWithSeveralLinesCut_SaysHowManyWereCut()
    {
        var lines = HistoryView.Lines([new ShellCommandRan(Start, "type big.txt", "first", 0, 100)]);

        (string, HistoryLineStyle)[] expected =
        [
            ("! type big.txt", HistoryLineStyle.Normal),
            ("first", HistoryLineStyle.Normal),
            ("(100 more lines cut)", HistoryLineStyle.Dim),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_ConversationStarted_ShowsNewConversation()
    {
        var lines = HistoryView.Lines([new ConversationStarted(Start, "conversation-1")]);

        (string, HistoryLineStyle)[] expected = [("New conversation", HistoryLineStyle.Dim)];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_ConversationStartedDuringATurn_ShowsNewConversationAboveTheTurnsMessages()
    {
        var lines = HistoryView.Lines(
        [
            new TurnStarted(Start, [new Message(MessageLabel.Typed, "list the files here")]),
            new ConversationStarted(Start, "thread-1"),
            new AgentAnswered(Start, "Files here."),
            new TurnEnded(Start, TurnOutcome.Completed, null),
        ]);

        (string, HistoryLineStyle)[] expected =
        [
            ("New conversation", HistoryLineStyle.Dim),
            ("", HistoryLineStyle.Normal),
            ("Me (typed): list the files here", HistoryLineStyle.Me),
            ("Files here.", HistoryLineStyle.Agent),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_ConversationStartedBeforeATurn_ReadsTheSame()
    {
        var lines = HistoryView.Lines(
        [
            new ConversationStarted(Start, "thread-1"),
            new TurnStarted(Start, [new Message(MessageLabel.Typed, "list the files here")]),
            new AgentAnswered(Start, "Files here."),
            new TurnEnded(Start, TurnOutcome.Completed, null),
        ]);

        (string, HistoryLineStyle)[] expected =
        [
            ("New conversation", HistoryLineStyle.Dim),
            ("", HistoryLineStyle.Normal),
            ("Me (typed): list the files here", HistoryLineStyle.Me),
            ("Files here.", HistoryLineStyle.Agent),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_ConversationStartedAfterATurnEnded_StaysAfterIt()
    {
        var lines = HistoryView.Lines(
        [
            new TurnStarted(Start, [new Message(MessageLabel.Me, "hi")]),
            new TurnEnded(Start, TurnOutcome.Completed, null),
            new ConversationStarted(Start, "thread-2"),
        ]);

        (string, HistoryLineStyle)[] expected =
        [
            ("Me: hi", HistoryLineStyle.Me),
            ("", HistoryLineStyle.Normal),
            ("New conversation", HistoryLineStyle.Dim),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_ErrorNotice_ShowsItsTextInErrorStyle()
    {
        var lines = HistoryView.Lines([new Notice(Start, "Could not save History: disk full", IsError: true)]);

        (string, HistoryLineStyle)[] expected = [("Could not save History: disk full", HistoryLineStyle.Error)];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_Notice_ShowsItsTextDimWhenItIsNotAnError()
    {
        var lines = HistoryView.Lines([new Notice(Start, "Slash commands aren't supported.", IsError: false)]);

        (string, HistoryLineStyle)[] expected = [("Slash commands aren't supported.", HistoryLineStyle.Dim)];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_RunningAndWaitingShellCommands_ShowTheOutputSoFarThenTheWaitingOnes()
    {
        var lines = HistoryView.Lines(
            [],
            runningShellCommand: "ping -t localhost",
            runningShellCommandOutput: ["", "Pinging localhost", "Reply"],
            waitingShellCommands: ["dir"]);

        (string, HistoryLineStyle)[] expected =
        [
            ("! ping -t localhost", HistoryLineStyle.Normal),
            ("Pinging localhost", HistoryLineStyle.Normal),
            ("Reply", HistoryLineStyle.Normal),
            ("", HistoryLineStyle.Normal),
            ("! dir  (waiting)", HistoryLineStyle.Dim),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    [Fact]
    public void Lines_RunningShellCommand_ComesAfterTheEvents()
    {
        var lines = HistoryView.Lines(
            [new ConversationStarted(Start, "conversation-1")],
            runningShellCommand: "dir",
            runningShellCommandOutput: ["Mode  Name"]);

        (string, HistoryLineStyle)[] expected =
        [
            ("New conversation", HistoryLineStyle.Dim),
            ("", HistoryLineStyle.Normal),
            ("! dir", HistoryLineStyle.Normal),
            ("Mode  Name", HistoryLineStyle.Normal),
        ];
        Assert.Equal(expected, Pairs(lines));
    }

    private static (string Text, HistoryLineStyle Style)[] Pairs(IEnumerable<HistoryLine> lines) =>
        lines.Select(line => (line.Text, line.Style)).ToArray();
}
