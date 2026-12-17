using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Sancho.History;
using Sancho.Providers;

namespace Sancho.Tests;

public class ClaudeCodeConversationTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    private static readonly PermissionOption Permission = new(
        "default", "Default", "Reads and searches; anything that needs approval is refused.", ["--permission-mode", "manual"]);

    [Fact]
    public async Task ReadTurnAsync_NotLoggedIn_FailsWithTheMessageShownOnce()
    {
        var run = await ReadTurn(NewConversation(), Recording("claude-not-logged-in.jsonl"));

        Assert.Equal(new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Failed, "Not logged in · Please run /login") }, run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_ResumeTargetNotFound_FailsAndCannotResume()
    {
        const string id = "3f6c2b1e-8d4a-4c55-9a77-0e2f5b9d1c42";
        var conversation = NewConversation(id);

        var run = await ReadTurn(conversation, Recording("claude-resume-not-found.jsonl"));

        Assert.Equal(new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Failed, $"No conversation found with session ID: {id}") }, run.Events);
        Assert.False(conversation.CanResume);
    }

    [Fact]
    public async Task ReadTurnAsync_RecordedTurnWithToolCalls_GivesTheToolCallThenTheAnswer()
    {
        const string id = "toolu_67b575d9cc5f07146ef79061";

        var run = await ReadTurn(NewConversation(), Recording("claude-turn-with-tool-calls.jsonl"));

        Assert.Equal(
            new HistoryEvent[]
            {
                new ToolCallStarted(Start, id, "PowerShell", "Get-ChildItem -Force | Select-Object Mode, Length, LastWriteTime, Name"),
                new ToolCallFinished(Start, id, true),
                new AgentAnswered(Start, "Two files:\n\n- `notes.txt` (10 bytes)\n- `todo.md` (10 bytes)"),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_RecordedRefusedToolCalls_FinishThemAsFailed()
    {
        const string writeId = "toolu_a8ddc65a957bf2e7b58544d7";
        const string shellId = "toolu_4188da48dda3bd1c70e92668";

        var run = await ReadTurn(NewConversation(), Recording("claude-refused-tool-call.jsonl"));

        var events = run.Events;
        Assert.Equal(6, events.Count);
        Assert.Equal(new ToolCallStarted(Start, writeId, "Write", @"C:\Projects\Sample\hello.txt"), events[0]);
        Assert.Equal(new ToolCallFinished(Start, writeId, false), events[1]);
        Assert.Equal(
            new ToolCallStarted(Start, shellId, "PowerShell", "Set-Content -Path \"hello.txt\" -Value \"hi\" -Encoding utf8; Get-Content \"hello.tx…"),
            events[2]);
        Assert.Equal(new ToolCallFinished(Start, shellId, false), events[3]);
        Assert.StartsWith("Blocked — file writes need an approval", Assert.IsType<AgentAnswered>(events[4]).Text, StringComparison.Ordinal);
        Assert.Equal(new TurnEnded(Start, TurnOutcome.Completed, null), events[5]);
    }

    [Fact]
    public async Task ReadTurnAsync_RecordedInterruptedTurn_EndsInterrupted()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var run = await ReadTurnWith(NewConversation(), Recording("claude-interrupted.jsonl"), cancellation.Token);

        AssertInterrupt(Assert.Single(run.Written));
        Assert.Equal(0, run.Kills);
        Assert.Equal(2, run.Events.Count);
        Assert.StartsWith("**The Keeper of Selwyn Light**", Assert.IsType<AgentAnswered>(run.Events[0]).Text, StringComparison.Ordinal);
        Assert.Equal(new TurnEnded(Start, TurnOutcome.Interrupted, null), run.Events[1]);
    }

    [Fact]
    public async Task ReadTurnAsync_RecordedResumedTurn_GivesOnlyItsOwnAnswer()
    {
        var conversation = NewConversation("bb64dd73-2587-435d-a811-a0cfa8015f6a");

        var run = await ReadTurn(conversation, Recording("claude-resumed.jsonl"));

        Assert.Equal(
            new HistoryEvent[]
            {
                new AgentAnswered(Start, "`hello.txt` containing `hi` — it was blocked, not created."),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
        Assert.True(conversation.CanResume);
    }

    [Fact]
    public async Task ReadTurnAsync_AnswerAndToolCall_GivesTheirEventsInOrder()
    {
        var run = await ReadTurn(NewConversation(), new[]
        {
            """{"type":"assistant","message":{"content":[{"type":"text","text":"Listing."},{"type":"tool_use","id":"t1","name":"Bash","input":{"command":"ls"}}]}}""",
            """{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t1"}]}}""",
            """{"type":"assistant","message":{"content":[{"type":"text","text":"Done."}]}}""",
            """{"type":"result","subtype":"success","is_error":false}""",
        });

        Assert.Equal(
            new HistoryEvent[]
            {
                new AgentAnswered(Start, "Listing."),
                new ToolCallStarted(Start, "t1", "Bash", "ls"),
                new ToolCallFinished(Start, "t1", true),
                new AgentAnswered(Start, "Done."),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_ToolResultWithError_FinishesTheToolCallAsFailed()
    {
        var run = await ReadTurn(NewConversation(), new[]
        {
            """{"type":"user","message":{"content":[{"type":"tool_result","tool_use_id":"t1","is_error":true}]}}""",
            """{"type":"result","subtype":"success","is_error":false}""",
        });

        Assert.Equal(new HistoryEvent[] { new ToolCallFinished(Start, "t1", false), new TurnEnded(Start, TurnOutcome.Completed, null) }, run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_ErrorSubtypeWithErrors_FailsWithTheErrorsJoined()
    {
        var run = await ReadTurn(NewConversation(), new[]
        {
            """{"type":"result","subtype":"error_during_execution","is_error":true,"errors":["a","b"]}""",
        });

        Assert.Equal(new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Failed, "a; b") }, run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_SkipsLinesThatArentJsonSystemOrSubagentLines()
    {
        var run = await ReadTurn(NewConversation(), new[]
        {
            "not json",
            "[]",
            """{"type":"system","subtype":"init"}""",
            """{"type":"assistant","parent_tool_use_id":"toolu_sub","message":{"content":[{"type":"text","text":"from a subagent"}]}}""",
            """{"type":"user","message":{"content":"a plain string, not blocks"}}""",
            """{"type":"result","subtype":"success","is_error":false}""",
        });

        Assert.Equal(new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Completed, null) }, run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_Cancelled_SendsTheInterruptAndEndsInterruptedAtTheResult()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        var run = await ReadTurnWith(NewConversation(), new[]
        {
            """{"type":"assistant","message":{"content":[{"type":"text","text":"Stopping."}]}}""",
            """{"type":"result","subtype":"error_during_execution","is_error":true}""",
        }, cancellation.Token);

        AssertInterrupt(Assert.Single(run.Written));
        Assert.Equal(0, run.Kills);
        Assert.Equal(
            new HistoryEvent[] { new AgentAnswered(Start, "Stopping."), new TurnEnded(Start, TurnOutcome.Interrupted, null) },
            run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_NoResultWithinThreeSecondsOfTheInterrupt_KillsAndEndsInterrupted()
    {
        var time = new FakeTimeProvider(Start);
        var conversation = NewConversation(time: time);
        var input = Channel.CreateUnbounded<string>();
        var output = Channel.CreateUnbounded<HistoryEvent>();
        var interruptWritten = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var kills = 0;
        using var cancellation = new CancellationTokenSource();

        var reading = conversation.ReadTurnAsync(
            input.Reader,
            _ =>
            {
                interruptWritten.TrySetResult();
                return Task.CompletedTask;
            },
            () => kills++,
            output.Writer,
            cancellation.Token);
        cancellation.Cancel();
        await interruptWritten.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        time.Advance(TimeSpan.FromMilliseconds(2900));
        Assert.False(reading.IsCompleted);
        Assert.Equal(0, kills);

        time.Advance(TimeSpan.FromMilliseconds(100));
        var ended = await reading.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        Assert.Equal(new TurnEnded(time.GetUtcNow(), TurnOutcome.Interrupted, null), ended);
        Assert.Equal(1, kills);
    }

    [Fact]
    public async Task ReadTurnAsync_LinesEndWithoutAResult_ReturnsNull()
    {
        var run = await ReadTurn(NewConversation(), new[]
        {
            """{"type":"assistant","message":{"content":[{"type":"text","text":"Half"}]}}""",
        });

        Assert.Null(run.Ended);
        Assert.Equal(new HistoryEvent[] { new AgentAnswered(Start, "Half") }, run.Events);
    }

    [Theory]
    [InlineData("command")]
    [InlineData("file_path")]
    [InlineData("path")]
    [InlineData("pattern")]
    [InlineData("query")]
    [InlineData("description")]
    public void Summary_TakesTheFirstKnownField(string field)
    {
        var input = new JsonObject { [field] = $"{field} value", ["unknown"] = "ignored" };

        Assert.Equal($"{field} value", ClaudeCodeConversation.Summary(input));
    }

    [Fact]
    public void Summary_SeveralKnownFields_TakesTheFirstInTheOrderListed()
    {
        var input = new JsonObject { ["description"] = "described", ["pattern"] = "searched", ["file_path"] = "file" };

        Assert.Equal("file", ClaudeCodeConversation.Summary(input));
    }

    [Fact]
    public void Summary_LongValue_IsCutTo80CharactersEndingInAnEllipsis()
    {
        var input = new JsonObject { ["command"] = new string('x', 100) };

        var summary = ClaudeCodeConversation.Summary(input);

        Assert.Equal(new string('x', 79) + "…", summary);
        Assert.Equal(80, summary.Length);
    }

    [Fact]
    public void Summary_MultipleLines_BecomeOne()
    {
        var input = new JsonObject { ["command"] = "first line\r\nsecond line\nthird" };

        Assert.Equal("first line second line third", ClaudeCodeConversation.Summary(input));
    }

    [Fact]
    public void Summary_NoKnownField_IsEmpty()
    {
        Assert.Equal(string.Empty, ClaudeCodeConversation.Summary(new JsonObject { ["unknown"] = "ignored" }));
        Assert.Equal(string.Empty, ClaudeCodeConversation.Summary(null));
    }

    [Fact]
    public void Arguments_NewConversation_NamesItWithSessionId()
    {
        var arguments = ClaudeCodeConversation.Arguments(["--permission-mode", "manual"], "3f6c2b1e-8d4a-4c55-9a77-0e2f5b9d1c42", resume: false);

        Assert.Equal(
            new[]
            {
                "-p", "--verbose", "--input-format", "stream-json", "--output-format", "stream-json", "--permission-prompts", "none",
                "--permission-mode", "manual", "--session-id", "3f6c2b1e-8d4a-4c55-9a77-0e2f5b9d1c42",
            },
            arguments);
    }

    [Fact]
    public void Arguments_ExistingConversation_ResumesIt()
    {
        var arguments = ClaudeCodeConversation.Arguments(["--permission-mode", "manual"], "3f6c2b1e-8d4a-4c55-9a77-0e2f5b9d1c42", resume: true);

        Assert.Equal(
            new[]
            {
                "-p", "--verbose", "--input-format", "stream-json", "--output-format", "stream-json", "--permission-prompts", "none",
                "--permission-mode", "manual", "--resume", "3f6c2b1e-8d4a-4c55-9a77-0e2f5b9d1c42",
            },
            arguments);
    }

    [Fact]
    public void Id_NewConversation_IsAGuidKnownBeforeTheFirstTurn()
    {
        Assert.True(Guid.TryParse(NewConversation().Id, out _));
    }

    [Fact]
    public void Id_ExistingConversation_IsTheOneGiven()
    {
        Assert.Equal("3f6c2b1e-8d4a-4c55-9a77-0e2f5b9d1c42", NewConversation("3f6c2b1e-8d4a-4c55-9a77-0e2f5b9d1c42").Id);
    }

    [Fact]
    public async Task RunTurn_ExecutableMissing_FailsWithCouldNotStart()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var conversation = new ClaudeCodeConversation(
            Path.Combine(temporary.Path, "no-such-claude.exe"), temporary.Path, Permission, null, new FakeTimeProvider(Start), NullLogger.Instance);

        var events = new List<HistoryEvent>();
        await foreach (var turnEvent in conversation.RunTurn("hello", cancellation.Token))
        {
            events.Add(turnEvent);
        }

        var ended = Assert.IsType<TurnEnded>(Assert.Single(events));
        Assert.Equal(TurnOutcome.Failed, ended.Outcome);
        Assert.NotNull(ended.Error);
        Assert.StartsWith("Could not start Claude Code: ", ended.Error, StringComparison.Ordinal);
    }

    private static ClaudeCodeConversation NewConversation(string? conversationId = null, TimeProvider? time = null) =>
        new("claude", Path.GetTempPath(), Permission, conversationId, time ?? new FakeTimeProvider(Start), NullLogger.Instance);

    private static string[] Recording(string name) => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Recordings", name));

    private static Task<TurnRun> ReadTurn(ClaudeCodeConversation conversation, IEnumerable<string> lines) =>
        ReadTurnWith(conversation, lines, TestContext.Current.CancellationToken);

    // Runs ReadTurnAsync over lines that are all waiting already, and returns what it wrote, what it returned and what it sent to events.
    private static async Task<TurnRun> ReadTurnWith(ClaudeCodeConversation conversation, IEnumerable<string> lines, CancellationToken cancellationToken)
    {
        var input = Channel.CreateUnbounded<string>();
        foreach (var line in lines)
        {
            input.Writer.TryWrite(line);
        }

        input.Writer.Complete();
        var output = Channel.CreateUnbounded<HistoryEvent>();
        var written = new List<string>();
        var kills = 0;
        var ended = await conversation.ReadTurnAsync(
            input.Reader,
            line =>
            {
                written.Add(line);
                return Task.CompletedTask;
            },
            () => kills++,
            output.Writer,
            cancellationToken);

        output.Writer.Complete();
        var events = new List<HistoryEvent>();
        while (output.Reader.TryRead(out var turnEvent))
        {
            events.Add(turnEvent);
        }

        return new TurnRun(ended, events, written, kills);
    }

    private static void AssertInterrupt(string line)
    {
        var request = JsonNode.Parse(line)!;
        Assert.Equal("control_request", request["type"]!.GetValue<string>());
        Assert.Equal("interrupt", request["request"]!["subtype"]!.GetValue<string>());
        Assert.False(string.IsNullOrEmpty(request["request_id"]!.GetValue<string>()));
    }

    private sealed record TurnRun(TurnEnded? Ended, IReadOnlyList<HistoryEvent> Events, IReadOnlyList<string> Written, int Kills);
}
