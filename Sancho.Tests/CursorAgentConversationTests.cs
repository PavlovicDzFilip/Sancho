using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Sancho.History;
using Sancho.Providers;

namespace Sancho.Tests;

// The cursor-*.jsonl files under Recordings are samples, not recordings: they're written from the lines Cursor Agent 2026.10.01's print mode
// writes, as its code shows, because its login had lapsed and no Turn could be recorded (see .scratch/sancho-v1/build-notes.md). Their
// Conversation ID is 3f2b9c1e-8a4d-4e6f-9b0a-1c2d3e4f5a6b.
public class CursorAgentConversationTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private const string ResumedId = "3f2b9c1e-8a4d-4e6f-9b0a-1c2d3e4f5a6b";

    private const string ProjectFolder = @"C:\work\project";

    private const string TypedText = "Me (typed): hello";

    // The stand-in Cursor Agent's script up to its output lines: it records its arguments and stdin in the folder it runs from.
    private static readonly string[] ScriptPrelude =
    [
        "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)",
        "$folder = Split-Path -Parent $PSCommandPath",
        "[System.IO.File]::WriteAllText((Join-Path $folder 'pid.txt'), [string]$PID)",
        "$all = [Environment]::GetCommandLineArgs()",
        "$first = 0",
        "for ($i = 0; $i -lt $all.Length; $i++) { if ($first -eq 0 -and $all[$i] -like '*cursor-agent.ps1') { $first = $i + 1 } }",
        "$run = @(Get-ChildItem -LiteralPath $folder -Filter 'arguments-*.txt').Count + 1",
        "[System.IO.File]::WriteAllText((Join-Path $folder \"arguments-$run.txt\"), (($all[$first..($all.Length - 1)]) -join [char]0), [System.Text.UTF8Encoding]::new($false))",
        "$text = [Console]::In.ReadToEnd()",
        "[System.IO.File]::AppendAllText((Join-Path $folder 'stdin.txt'), $text, [System.Text.UTF8Encoding]::new($false))",
    ];

    [Fact]
    public async Task ReadTurnAsync_SampleTurnWithToolCalls_GivesTheAnswersAndTheToolCall()
    {
        using var conversation = NewConversation();
        Assert.Null(conversation.Id);

        var run = await ReadTurn(conversation, Recording("cursor-turn-with-tool-calls.jsonl"));

        Assert.Equal(
            new HistoryEvent[]
            {
                new AgentAnswered(Start, "I'll list the files in this folder."),
                new ToolCallStarted(Start, "t:toolu_01SampleListCall", "List", @"C:\work\project"),
                new ToolCallFinished(Start, "t:toolu_01SampleListCall", true),
                new AgentAnswered(Start, "Files here:\n\n- `notes.txt`\n- `todo.md`"),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
        Assert.Equal(new TurnEnded(Start, TurnOutcome.Completed, null), run.Ended);
        Assert.Equal(ResumedId, conversation.Id);
        Assert.True(conversation.CanResume);
        Assert.Equal(0, run.Kills);
    }

    [Fact]
    public async Task ReadTurnAsync_SampleResumedTurn_GivesItsAnswer()
    {
        using var conversation = NewConversation(ResumedId);

        var run = await ReadTurn(conversation, Recording("cursor-resumed.jsonl"));

        Assert.Equal(
            new HistoryEvent[]
            {
                new AgentAnswered(Start, "You asked me to list the files here."),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
        Assert.Equal(ResumedId, conversation.Id);
        Assert.True(conversation.CanResume);
    }

    [Fact]
    public async Task ReadTurnAsync_SampleTurnStoppedDuringACommand_KillsCursorAgentAndFinishesTheCommandAsFailed()
    {
        using var conversation = NewConversation(ResumedId);
        var input = Channel.CreateUnbounded<string>();
        foreach (var line in Recording("cursor-interrupted.jsonl"))
        {
            input.Writer.TryWrite(line);
        }

        // Cursor Agent is still running, so the lines stay open until the Turn is stopped.
        var output = Channel.CreateUnbounded<HistoryEvent>();
        var kills = 0;
        using var stop = new CancellationTokenSource();
        var reading = conversation.ReadTurnAsync(input.Reader, () => null, () => kills++, output.Writer, "t", stop.Token);

        var events = new List<HistoryEvent>();
        do
        {
            events.Add(await output.Reader.ReadAsync(TestContext.Current.CancellationToken).AsTask()
                .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        }
        while (events[^1] is not ToolCallStarted);

        stop.Cancel();
        var ended = await reading.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        output.Writer.Complete();
        while (output.Reader.TryRead(out var turnEvent))
        {
            events.Add(turnEvent);
        }

        Assert.Equal(
            new HistoryEvent[]
            {
                new AgentAnswered(Start, "Running it now."),
                new ToolCallStarted(Start, "t:toolu_01SampleShellCall", "Shell", "Start-Sleep -Seconds 30"),
                new ToolCallFinished(Start, "t:toolu_01SampleShellCall", false),
                new TurnEnded(Start, TurnOutcome.Interrupted, null),
            },
            events);
        Assert.Equal(new TurnEnded(Start, TurnOutcome.Interrupted, null), ended);
        Assert.Equal(1, kills);
    }

    [Theory]
    [InlineData("""{"type":"result","is_error":true,"result":"denied"}""", "denied")]
    [InlineData("""{"type":"result","is_error":true,"error":"model unavailable"}""", "model unavailable")]
    [InlineData("""{"type":"result","subtype":"error"}""", "Cursor Agent reported an error.")]
    public async Task ReadTurnAsync_FailedResult_FailsWithItsErrorOnce(string result, string error)
    {
        using var conversation = NewConversation();

        var run = await ReadTurn(conversation, [result]);

        Assert.Equal(new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Failed, error) }, run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_ToolCallRunningWhenTheResultFails_FinishesAsFailedBeforeTheTurnEnds()
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[]
        {
            """{"type":"tool_call","subtype":"started","call_id":"c1","tool_call":{"shellToolCall":{"args":{"command":"dir"}}}}""",
            """{"type":"result","is_error":true,"result":"denied"}""",
        });

        Assert.Equal(
            new HistoryEvent[]
            {
                new ToolCallStarted(Start, "t:c1", "Shell", "dir"),
                new ToolCallFinished(Start, "t:c1", false),
                new TurnEnded(Start, TurnOutcome.Failed, "denied"),
            },
            run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_OutputEndsWithoutAResult_FailsWithTheLastErrorLine()
    {
        using var conversation = NewConversation();
        const string errorLine =
            "Error: Authentication required. Please run 'agent login' first, or set CURSOR_API_KEY environment variable.";

        var run = await ReadTurn(conversation, [], errorLine);

        Assert.Equal(
            new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Failed, "Cursor Agent stopped unexpectedly: " + errorLine) },
            run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_OutputEndsWithNoErrorLine_FailsStoppedUnexpectedly()
    {
        using var conversation = NewConversation();

        var run = await ReadTurn(conversation, []);

        Assert.Equal(new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Failed, "Cursor Agent stopped unexpectedly.") }, run.Events);
    }

    [Theory]
    [InlineData("""{"shellToolCall":{"args":{"command":"dir"},"result":{"success":{}}}}""", true)]
    [InlineData("""{"shellToolCall":{"args":{"command":"dir"},"result":{"error":{"error":"missing file"}}}}""", false)]
    [InlineData("""{"shellToolCall":{"args":{"command":"dir"},"result":{"failure":{"exitCode":1}}}}""", false)]
    [InlineData("""{"shellToolCall":{"args":{"command":"dir"},"result":{"rejected":{}}}}""", false)]
    [InlineData("""{"shellToolCall":{"args":{"command":"dir"}}}""", true)]
    public async Task ReadTurnAsync_ToolCallCompleted_SucceedsOnlyWhenItsResultSucceeds(string toolCall, bool succeeded)
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[]
        {
            """{"type":"tool_call","subtype":"started","call_id":"c1","tool_call":{"shellToolCall":{"args":{"command":"dir"}}}}""",
            """{"type":"tool_call","subtype":"completed","call_id":"c1","tool_call":""" + toolCall + "}",
            """{"type":"result","subtype":"success","is_error":false,"result":"done"}""",
        });

        Assert.Equal(
            new HistoryEvent[]
            {
                new ToolCallStarted(Start, "t:c1", "Shell", "dir"),
                new ToolCallFinished(Start, "t:c1", succeeded),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_ToolCallCompletedWithoutStarting_StartsAndFinishesIt()
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[]
        {
            """{"type":"tool_call","subtype":"completed","call_id":"c1","tool_call":{"shellToolCall":{"args":{"command":"dir"},"result":{"success":{}}}}}""",
            """{"type":"result","subtype":"success","is_error":false,"result":"done"}""",
        });

        Assert.Equal(
            new HistoryEvent[]
            {
                new ToolCallStarted(Start, "t:c1", "Shell", "dir"),
                new ToolCallFinished(Start, "t:c1", true),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_ToolCallCompletedTwice_GivesItsEventsOnce()
    {
        using var conversation = NewConversation();
        var completed = """{"type":"tool_call","subtype":"completed","call_id":"c1","tool_call":{"shellToolCall":{"args":{"command":"dir"},"result":{"success":{}}}}}""";
        var run = await ReadTurn(conversation, new[]
        {
            """{"type":"tool_call","subtype":"started","call_id":"c1","tool_call":{"shellToolCall":{"args":{"command":"dir"}}}}""",
            completed,
            completed,
            """{"type":"result","subtype":"success","is_error":false,"result":"done"}""",
        });

        Assert.Equal(
            new HistoryEvent[]
            {
                new ToolCallStarted(Start, "t:c1", "Shell", "dir"),
                new ToolCallFinished(Start, "t:c1", true),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
    }

    [Theory]
    [InlineData("""{"shellToolCall":{"args":{"command":"Get-ChildItem -Force"}}}""", "Shell", "Get-ChildItem -Force")]
    [InlineData("""{"readToolCall":{"args":{"path":"C:\\work\\project\\notes.txt"}}}""", "Read", @"C:\work\project\notes.txt")]
    [InlineData("""{"editToolCall":{"args":{"path":"notes.txt"}}}""", "Edit", "notes.txt")]
    [InlineData("""{"grepToolCall":{"args":{"pattern":"TODO","path":"src"}}}""", "Grep", "TODO")]
    [InlineData("""{"globToolCall":{"args":{"globPattern":"**/*.cs"}}}""", "Glob", "**/*.cs")]
    [InlineData("""{"semSearchToolCall":{"args":{"query":"where the config is loaded"}}}""", "SemSearch", "where the config is loaded")]
    [InlineData("""{"webSearchToolCall":{"args":{"searchTerm":"dotnet TimeProvider"}}}""", "WebSearch", "dotnet TimeProvider")]
    [InlineData("""{"webFetchToolCall":{"args":{"url":"https://example.com/docs"}}}""", "WebFetch", "https://example.com/docs")]
    [InlineData("""{"mcpToolCall":{"args":{"providerIdentifier":"github","toolName":"create_issue"}}}""", "MCP", "github.create_issue")]
    [InlineData("""{"lsToolCall":{"args":{"path":"src"}}}""", "List", "src")]
    [InlineData("""{"taskToolCall":{"args":{"description":"Find the tests"}}}""", "Task", "Find the tests")]
    [InlineData("""{"updateTodosToolCall":{"args":{"todos":[{"content":"Find the tests"}]}}}""", "UpdateTodos", "")]
    [InlineData("""{"futureThingToolCall":{}}""", "FutureThing", "")]
    public async Task ReadTurnAsync_ToolCallStarted_GivesItsNameAndSummary(string toolCall, string tool, string summary)
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[]
        {
            """{"type":"tool_call","subtype":"started","call_id":"c1","tool_call":""" + toolCall + "}",
            """{"type":"tool_call","subtype":"completed","call_id":"c1","tool_call":""" + toolCall + "}",
            """{"type":"result","subtype":"success","is_error":false,"result":"done"}""",
        });

        Assert.Equal(
            new HistoryEvent[]
            {
                new ToolCallStarted(Start, "t:c1", tool, summary),
                new ToolCallFinished(Start, "t:c1", true),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
    }

    [Fact]
    public void Summary_LongCommand_IsCutTo80Characters()
    {
        var detail = new JsonObject
        {
            ["args"] = new JsonObject { ["command"] = new string('x', 200) },
        };

        Assert.Equal(new string('x', 79) + "…", CursorAgentConversation.Summary("shellToolCall", detail));
    }

    [Fact]
    public async Task ReadTurnAsync_SkipsLinesItDoesNotUse()
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[]
        {
            "not json",
            "[]",
            "\"text\"",
            """{"type":"thinking","subtype":"delta","text":"Thinking."}""",
            """{"type":"user","message":{"role":"user","content":[{"type":"text","text":"Me (typed): hi"}]}}""",
            """{"type":"retry","attempt":1}""",
            """{"type":"connection","status":"reconnecting"}""",
            """{"type":"interaction_query","id":"q1"}""",
            """{"type":"tool_call","subtype":"delta","call_id":"c1","tool_call":{"shellToolCall":{"args":{"command":"dir"}}}}""",
            """{"type":"tool_call","subtype":"started","tool_call":{"shellToolCall":{"args":{"command":"dir"}}}}""",
            """{"type":"tool_call","subtype":"started","call_id":"c2","tool_call":{"name":"shell"}}""",
            """{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"  "}]}}""",
            """{"type":"assistant","message":{"role":"assistant","content":[{"type":"image","data":"AAAA"}]}}""",
            """{"type":"result","subtype":"success","is_error":false,"result":"done"}""",
        });

        Assert.Equal(new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Completed, null) }, run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_CancelledBeforeAnyLine_KillsAndEndsInterrupted()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();

        using var conversation = NewConversation();
        var run = await ReadTurnFrom(conversation, Channel.CreateUnbounded<string>().Reader, null, cancellation.Token);

        Assert.Equal(new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Interrupted, null) }, run.Events);
        Assert.Equal(1, run.Kills);
    }

    [Theory]
    [MemberData(nameof(ArgumentCases))]
    public void Arguments_EachPermissionOption_NewAndResumedConversation(string permissionId, string? conversationId, string[] expected)
    {
        Assert.Equal(expected, CursorAgentConversation.Arguments(Permission(permissionId).Arguments, ProjectFolder, conversationId, TypedText));
    }

    public static TheoryData<string, string?, string[]> ArgumentCases() => new()
    {
        { "default", null, ["-p", "--output-format", "stream-json", "--workspace", ProjectFolder, "--trust", TypedText] },
        { "default", ResumedId, ["-p", "--output-format", "stream-json", "--workspace", ProjectFolder, "--trust", "--resume", ResumedId, TypedText] },
        { "force", null, ["-p", "--output-format", "stream-json", "--workspace", ProjectFolder, "--trust", "--force", TypedText] },
        { "force", ResumedId, ["-p", "--output-format", "stream-json", "--workspace", ProjectFolder, "--trust", "--resume", ResumedId, "--force", TypedText] },
    };

    [Fact]
    public async Task RunTurn_ExecutableMissing_FailsWithCouldNotStart()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(30));
        using var conversation = new CursorAgentConversation(
            new ProviderLaunch(Path.Combine(temporary.Path, "no-such-cursor-agent.exe"), []),
            temporary.Path,
            Permission("default"),
            null,
            new FakeTimeProvider(Start),
            NullLogger.Instance);

        var events = await RunTurnEvents(conversation, "hello", cancellation.Token);

        var ended = Assert.IsType<TurnEnded>(Assert.Single(events));
        Assert.Equal(TurnOutcome.Failed, ended.Outcome);
        Assert.NotNull(ended.Error);
        Assert.StartsWith("Could not start Cursor Agent: ", ended.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunTurn_CommandLineOneCharacterOverTheLimit_FailsWithoutStartingCursorAgent()
    {
        using var temporary = new TemporaryDirectory();
        var launch = StandInCursorAgent(temporary, []);
        var permission = Permission("default");
        using var conversation = new CursorAgentConversation(launch, temporary.Path, permission, null, new FakeTimeProvider(Start), NullLogger.Instance);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(30));

        // A plain text adds one character to the command line for each of its characters; an empty text adds two quotes instead.
        var empty = launch.CommandLineLength(CursorAgentConversation.Arguments(permission.Arguments, temporary.Path, null, string.Empty));
        var text = new string('x', ProviderLaunch.MaxCommandLineLength - empty + 3);

        var events = await RunTurnEvents(conversation, text, cancellation.Token);

        Assert.Equal(
            new HistoryEvent[]
            {
                new TurnEnded(
                    Start,
                    TurnOutcome.Failed,
                    "This turn is too long for Cursor Agent: its command line would be 32,767 characters, and Windows allows 32,766."),
            },
            events);
        Assert.False(File.Exists(Path.Combine(temporary.Path, "pid.txt")));
    }

    [Fact]
    public async Task RunTurn_CommandLineAtTheLimit_StartsCursorAgent()
    {
        using var temporary = new TemporaryDirectory();
        var launch = StandInCursorAgent(temporary, ["""{"type":"result","subtype":"success","is_error":false,"result":"done"}"""]);
        var permission = Permission("default");
        using var conversation = new CursorAgentConversation(launch, temporary.Path, permission, null, new FakeTimeProvider(Start), NullLogger.Instance);
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(30));

        // A plain text adds one character to the command line for each of its characters; an empty text adds two quotes instead.
        var empty = launch.CommandLineLength(CursorAgentConversation.Arguments(permission.Arguments, temporary.Path, null, string.Empty));
        var text = new string('x', ProviderLaunch.MaxCommandLineLength - empty + 2);
        Assert.Equal(
            ProviderLaunch.MaxCommandLineLength,
            launch.CommandLineLength(CursorAgentConversation.Arguments(permission.Arguments, temporary.Path, null, text)));

        var events = await RunTurnEvents(conversation, text, cancellation.Token);

        Assert.Equal(new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Completed, null) }, events);
        Assert.True(File.Exists(Path.Combine(temporary.Path, "pid.txt")));
    }

    [Fact]
    public async Task RunTurn_StandInCursorAgent_SendsTheTextAsAnArgumentAndResumesOnTheNextTurn()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(30));
        var launch = StandInCursorAgent(
            temporary,
            [
                """{"type":"system","subtype":"init","session_id":"chat-1"}""",
                """{"type":"tool_call","subtype":"started","call_id":"call-1","tool_call":{"shellToolCall":{"args":{"command":"dir"}}}}""",
                """{"type":"tool_call","subtype":"completed","call_id":"call-1","tool_call":{"shellToolCall":{"args":{"command":"dir"},"result":{"success":{}}}}}""",
                """{"type":"assistant","message":{"role":"assistant","content":[{"type":"text","text":"caf\u00e9 \u2713"}]}}""",
                """{"type":"result","subtype":"success","is_error":false,"result":"caf\u00e9 \u2713"}""",
            ]);
        using var conversation = new CursorAgentConversation(launch, temporary.Path, Permission("force"), null, TimeProvider.System, NullLogger.Instance);
        const string firstText = "Me (typed): héllo \"quoted\" $env:PATH (x)\nOthers: -p --force";

        var first = await RunTurnEvents(conversation, firstText, cancellation.Token);
        Assert.Equal("chat-1", conversation.Id);
        var second = await RunTurnEvents(conversation, "second", cancellation.Token);

        Assert.Equal(4, first.Count);
        var started = Assert.IsType<ToolCallStarted>(first[0]);
        Assert.Equal("Shell", started.Tool);
        Assert.Equal("dir", started.Summary);
        Assert.Equal(new ToolCallFinished(first[1].Timestamp, started.Id, true), first[1]);
        Assert.Equal(new AgentAnswered(first[2].Timestamp, "café ✓"), first[2]);
        Assert.Equal(new TurnEnded(first[3].Timestamp, TurnOutcome.Completed, null), first[3]);

        Assert.Equal(4, second.Count);
        Assert.NotEqual(started.Id, Assert.IsType<ToolCallStarted>(second[0]).Id);
        Assert.Equal(
            new[] { "-p", "--output-format", "stream-json", "--workspace", temporary.Path, "--trust", "--force", firstText },
            ReadArguments(temporary, 1));
        Assert.Equal(
            new[] { "-p", "--output-format", "stream-json", "--workspace", temporary.Path, "--trust", "--resume", "chat-1", "--force", "second" },
            ReadArguments(temporary, 2));
        Assert.Equal(string.Empty, File.ReadAllText(Path.Combine(temporary.Path, "stdin.txt"), Encoding.UTF8));
    }

    [Fact]
    public async Task RunTurn_Stopped_KillsCursorAgentAndFinishesTheRunningToolCallAsFailed()
    {
        using var temporary = new TemporaryDirectory();
        var launch = StandInCursorAgent(
            temporary,
            [
                """{"type":"system","subtype":"init","session_id":"chat-1"}""",
                """{"type":"tool_call","subtype":"started","call_id":"call-1","tool_call":{"shellToolCall":{"args":{"command":"Start-Sleep -Seconds 60"}}}}""",
            ],
            "Start-Sleep -Seconds 60");
        using var conversation = new CursorAgentConversation(launch, temporary.Path, Permission("default"), null, new FakeTimeProvider(Start), NullLogger.Instance);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        stop.CancelAfter(TimeSpan.FromSeconds(30));

        var events = new List<HistoryEvent>();
        await foreach (var turnEvent in conversation.RunTurn("hello", stop.Token))
        {
            events.Add(turnEvent);
            if (turnEvent is ToolCallStarted)
            {
                stop.Cancel();
            }
        }

        Assert.Equal(3, events.Count);
        var started = Assert.IsType<ToolCallStarted>(events[0]);
        Assert.Equal(new ToolCallStarted(Start, started.Id, "Shell", "Start-Sleep -Seconds 60"), started);
        Assert.Equal(new ToolCallFinished(Start, started.Id, false), events[1]);
        Assert.Equal(new TurnEnded(Start, TurnOutcome.Interrupted, null), events[2]);
        AssertStandInExited(temporary);
    }

    [Fact]
    public async Task RunTurn_CursorAgentStillRunningAfterItsTurn_IsKilledAfterFiveSeconds()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(30));
        var launch = StandInCursorAgent(
            temporary,
            [
                """{"type":"system","subtype":"init","session_id":"chat-1"}""",
                """{"type":"result","subtype":"success","is_error":false,"result":"done"}""",
            ],
            "Start-Sleep -Seconds 60");
        var time = new FakeTimeProvider(Start);
        using var conversation = new CursorAgentConversation(launch, temporary.Path, Permission("default"), null, time, NullLogger.Instance);
        var turn = conversation.RunTurn("hello", cancellation.Token).GetAsyncEnumerator(cancellation.Token);

        Assert.True(await turn.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.Equal(new TurnEnded(Start, TurnOutcome.Completed, null), turn.Current);

        // The TurnEnded comes first. The conversation then waits for Cursor Agent to exit, and kills it once five seconds of fake time have passed.
        var next = turn.MoveNextAsync().AsTask();
        await Task.WhenAny(next, Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken));
        Assert.False(next.IsCompleted);

        for (var tries = 0; tries < 30 && !next.IsCompleted; tries++)
        {
            time.Advance(TimeSpan.FromSeconds(1));
            await Task.WhenAny(next, Task.Delay(TimeSpan.FromMilliseconds(100), TestContext.Current.CancellationToken));
        }

        Assert.False(await next.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        AssertStandInExited(temporary);
    }

    // Writes cursor-agent.ps1 into the folder, printing each output line and then running lastLine, if there is one. The launch runs it with
    // -File, which passes every argument to the script as it is. The full path of PowerShell makes the command line the tests measure the one
    // Windows receives.
    private static ProviderLaunch StandInCursorAgent(TemporaryDirectory temporary, IEnumerable<string> output, string? lastLine = null)
    {
        var lines = new List<string>(ScriptPrelude);
        lines.AddRange(output.Select(line => $"[Console]::Out.WriteLine('{line.Replace("'", "''")}')"));
        if (lastLine is not null)
        {
            lines.Add(lastLine);
        }

        var script = Path.Combine(temporary.Path, "cursor-agent.ps1");
        File.WriteAllLines(script, lines, Encoding.ASCII);
        return new ProviderLaunch(
            PathSearch.Find("pwsh") ?? PathSearch.Find("powershell") ?? "powershell.exe",
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", script]);
    }

    private static async Task<List<HistoryEvent>> RunTurnEvents(CursorAgentConversation conversation, string text, CancellationToken cancellationToken)
    {
        var events = new List<HistoryEvent>();
        await foreach (var turnEvent in conversation.RunTurn(text, cancellationToken))
        {
            events.Add(turnEvent);
        }

        return events;
    }

    // The stand-in writes its process ID to pid.txt. That process must be gone, or exit within 10 seconds.
    private static void AssertStandInExited(TemporaryDirectory temporary)
    {
        var processId = int.Parse(File.ReadAllText(Path.Combine(temporary.Path, "pid.txt")));
        try
        {
            using var process = Process.GetProcessById(processId);
            Assert.True(process.WaitForExit(TimeSpan.FromSeconds(10)));
        }
        catch (ArgumentException)
        {
            // Process.GetProcessById throws once the process has exited.
        }
    }

    // The arguments that the stand-in's run number {run} wrote, joined with NUL characters.
    private static string[] ReadArguments(TemporaryDirectory temporary, int run) =>
        File.ReadAllText(Path.Combine(temporary.Path, $"arguments-{run}.txt"), Encoding.UTF8).Split('\0');

    private static PermissionOption Permission(string id) =>
        new CursorAgentProvider(TimeProvider.System, NullLogger<CursorAgentProvider>.Instance).PermissionOptions.Single(option => option.Id == id);

    private static CursorAgentConversation NewConversation(string? conversationId = null, TimeProvider? time = null) =>
        new(new ProviderLaunch("cursor-agent", []), Path.GetTempPath(), Permission("default"), conversationId, time ?? new FakeTimeProvider(Start), NullLogger.Instance);

    private static string[] Recording(string name) => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Recordings", name));

    private static Task<TurnRun> ReadTurn(CursorAgentConversation conversation, IEnumerable<string> lines, string? lastErrorLine = null)
    {
        var input = Channel.CreateUnbounded<string>();
        foreach (var line in lines)
        {
            input.Writer.TryWrite(line);
        }

        input.Writer.Complete();
        return ReadTurnFrom(conversation, input.Reader, lastErrorLine, TestContext.Current.CancellationToken);
    }

    // Runs ReadTurnAsync over the lines, and returns what it ended with, what it wrote to events and how often it killed Cursor Agent.
    private static async Task<TurnRun> ReadTurnFrom(
        CursorAgentConversation conversation, ChannelReader<string> lines, string? lastErrorLine, CancellationToken cancellationToken)
    {
        var output = Channel.CreateUnbounded<HistoryEvent>();
        var kills = 0;
        var ended = await conversation.ReadTurnAsync(lines, () => lastErrorLine, () => kills++, output.Writer, "t", cancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);

        output.Writer.Complete();
        var events = new List<HistoryEvent>();
        while (output.Reader.TryRead(out var turnEvent))
        {
            events.Add(turnEvent);
        }

        return new TurnRun(ended, events, kills);
    }

    private sealed record TurnRun(TurnEnded Ended, IReadOnlyList<HistoryEvent> Events, int Kills);
}
