using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Sancho.History;
using Sancho.Providers;

namespace Sancho.Tests;

public class CodexConversationTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 17, 12, 0, 0, TimeSpan.Zero);

    private static readonly PermissionOption ReadOnly = new(
        "read-only", "Read only", "Reads files and runs commands that change nothing.", ["--sandbox", "read-only"]);

    private const string ResumedId = "019b2c3d-4e5f-7a6b-8c9d-0e1f2a3b4c5d";

    // The stand-in Codex's script up to its output lines: it records its arguments and stdin in the folder it runs from.
    private static readonly string[] ScriptPrelude =
    [
        "[Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false)",
        "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false)",
        "$folder = Split-Path -Parent $PSCommandPath",
        "[System.IO.File]::WriteAllText((Join-Path $folder 'pid.txt'), [string]$PID)",
        "$all = [Environment]::GetCommandLineArgs()",
        "$first = 0",
        "for ($i = 0; $i -lt $all.Length; $i++) { if ($all[$i] -like '*codex.ps1') { $first = $i + 1 } }",
        "[System.IO.File]::AppendAllText((Join-Path $folder 'arguments.txt'), (($all[$first..($all.Length - 1)]) -join ' ') + [char]10)",
        "$text = [Console]::In.ReadToEnd()",
        "[System.IO.File]::AppendAllText((Join-Path $folder 'stdin.txt'), $text, [System.Text.UTF8Encoding]::new($false))",
    ];

    [Fact]
    public async Task ReadTurnAsync_RecordedTurnWithToolCalls_GivesTheAnswersAndTheToolCall()
    {
        using var conversation = NewConversation();
        Assert.Null(conversation.Id);

        var run = await ReadTurn(conversation, Recording("codex-turn-with-tool-calls.jsonl"));

        Assert.Equal(
            new HistoryEvent[]
            {
                new AgentAnswered(Start, "I’ll list the files in the current workspace folder."),
                new ToolCallStarted(Start, "t:item_1", "Shell", "Get-ChildItem -Force | Select-Object Mode, Name"),
                new ToolCallFinished(Start, "t:item_1", true),
                new AgentAnswered(Start, "Files here:\n\n- `notes.txt`\n- `todo.md`"),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
        Assert.Equal(new TurnEnded(Start, TurnOutcome.Completed, null), run.Ended);
        Assert.Equal("019b2c3d-4e5f-7a6b-8c9d-0e1f2a3b4c5d", conversation.Id);
        Assert.True(conversation.CanResume);
        Assert.Equal(0, run.Kills);
    }

    [Fact]
    public async Task ReadTurnAsync_RecordedResumedTurn_GivesItsAnswer()
    {
        using var conversation = NewConversation(ResumedId);

        var run = await ReadTurn(conversation, Recording("codex-resumed.jsonl"));

        Assert.Equal(
            new HistoryEvent[]
            {
                new AgentAnswered(Start, "You asked: “list the files here”"),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
        Assert.Equal(ResumedId, conversation.Id);
        Assert.True(conversation.CanResume);
    }

    [Fact]
    public async Task ReadTurnAsync_RecordedTurnFailed_FailsWithItsMessageOnce()
    {
        using var conversation = NewConversation();

        var run = await ReadTurn(conversation, Recording("codex-turn-failed.jsonl"));

        Assert.Equal(
            new HistoryEvent[]
            {
                new TurnEnded(
                    Start,
                    TurnOutcome.Failed,
                    "The 'sancho-no-such-model' model is not supported when using Codex with a ChatGPT account."),
            },
            run.Events);
        Assert.Equal("019b2c3d-6f70-7182-93a4-b5c6d7e8f901", conversation.Id);
    }

    [Fact]
    public async Task ReadTurnAsync_RecordedTurnStoppedDuringACommand_KillsCodexAndFinishesTheCommandAsFailed()
    {
        using var conversation = NewConversation(ResumedId);
        var input = Channel.CreateUnbounded<string>();
        foreach (var line in Recording("codex-interrupted.jsonl"))
        {
            input.Writer.TryWrite(line);
        }

        // Codex is still running, so the lines stay open until the Turn is stopped.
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
                new AgentAnswered(Start, "I’ll run the 25-second PowerShell sleep and report when it exits."),
                new ToolCallStarted(Start, "t:item_1", "Shell", "Start-Sleep -Seconds 25"),
                new ToolCallFinished(Start, "t:item_1", false),
                new TurnEnded(Start, TurnOutcome.Interrupted, null),
            },
            events);
        Assert.Equal(new TurnEnded(Start, TurnOutcome.Interrupted, null), ended);
        Assert.Equal(1, kills);
    }

    [Fact]
    public async Task ReadTurnAsync_ErrorThenTurnCompleted_Completes()
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[]
        {
            """{"type":"error","message":"Reconnecting... 1/5"}""",
            """{"type":"turn.completed"}""",
        });

        Assert.Equal(new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Completed, null) }, run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_ErrorThenOutputEnds_FailsWithTheError()
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[] { """{"type":"error","message":"stream disconnected"}""" });

        Assert.Equal(new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Failed, "stream disconnected") }, run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_OutputEndsWithoutATurnEvent_FailsWithTheLastErrorLine()
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[] { """{"type":"thread.started","thread_id":"thread-1"}""" }, "boom");

        Assert.Equal(new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Failed, "Codex stopped unexpectedly: boom") }, run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_OutputEndsWithNoErrorLine_FailsStoppedUnexpectedly()
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, []);

        Assert.Equal(new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Failed, "Codex stopped unexpectedly.") }, run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_ResumeTargetNotFound_FailsAndCannotResume()
    {
        const string id = "7d3c9a52-1b4e-4f8a-9c61-2e5f0a8b3d17";
        const string errorLine =
            "Error: thread/resume: thread/resume failed: no rollout found for thread id 7d3c9a52-1b4e-4f8a-9c61-2e5f0a8b3d17 (code -32600)";
        using var conversation = NewConversation(id);

        var run = await ReadTurn(conversation, [], errorLine);

        Assert.Equal(
            new HistoryEvent[] { new TurnEnded(Start, TurnOutcome.Failed, "Codex can't resume this conversation: " + errorLine) },
            run.Events);
        Assert.False(conversation.CanResume);
    }

    [Fact]
    public async Task ReadTurnAsync_ToolCallRunningWhenTheTurnFails_FinishesAsFailed()
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[]
        {
            """{"type":"item.started","item":{"id":"item_1","type":"command_execution","command":"dir","status":"in_progress"}}""",
            """{"type":"turn.failed","error":{"message":"x"}}""",
        });

        Assert.Equal(
            new HistoryEvent[]
            {
                new ToolCallStarted(Start, "t:item_1", "Shell", "dir"),
                new ToolCallFinished(Start, "t:item_1", false),
                new TurnEnded(Start, TurnOutcome.Failed, "x"),
            },
            run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_FileChangeCompletedWithoutStarting_StartsAndFinishesIt()
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[]
        {
            """{"type":"item.completed","item":{"id":"item_3","type":"file_change","changes":[{"path":"C:\\Projects\\Sample\\a.txt","kind":"add"},{"path":"C:\\Projects\\Sample\\b.txt","kind":"update"}],"status":"completed"}}""",
            """{"type":"turn.completed"}""",
        });

        Assert.Equal(
            new HistoryEvent[]
            {
                new ToolCallStarted(Start, "t:item_3", "Edit", @"C:\Projects\Sample\a.txt, C:\Projects\Sample\b.txt"),
                new ToolCallFinished(Start, "t:item_3", true),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_McpToolCallAndWebSearch_GiveTheirNamesAndSummaries()
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[]
        {
            """{"type":"item.started","item":{"id":"item_1","type":"mcp_tool_call","server":"github","tool":"search_issues","status":"in_progress","error":null}}""",
            """{"type":"item.completed","item":{"id":"item_1","type":"mcp_tool_call","server":"github","tool":"search_issues","status":"completed","error":null}}""",
            """{"type":"item.started","item":{"id":"item_2","type":"web_search","query":"dotnet TimeProvider"}}""",
            """{"type":"item.completed","item":{"id":"item_2","type":"web_search","query":"dotnet TimeProvider"}}""",
            """{"type":"turn.completed"}""",
        });

        Assert.Equal(
            new HistoryEvent[]
            {
                new ToolCallStarted(Start, "t:item_1", "MCP", "github.search_issues"),
                new ToolCallFinished(Start, "t:item_1", true),
                new ToolCallStarted(Start, "t:item_2", "WebSearch", "dotnet TimeProvider"),
                new ToolCallFinished(Start, "t:item_2", true),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
    }

    [Theory]
    [InlineData("""{"id":"item_1","type":"command_execution","command":"dir","status":"failed","exit_code":1}""")]
    [InlineData("""{"id":"item_1","type":"command_execution","command":"dir","status":"completed","exit_code":2}""")]
    [InlineData("""{"id":"item_1","type":"command_execution","command":"dir","status":"declined","exit_code":null}""")]
    [InlineData("""{"id":"item_1","type":"command_execution","command":"dir","status":"in_progress","exit_code":null}""")]
    [InlineData("""{"id":"item_1","type":"mcp_tool_call","server":"github","tool":"search_issues","status":"failed"}""")]
    [InlineData("""{"id":"item_1","type":"mcp_tool_call","server":"github","tool":"search_issues","status":"completed","error":{"message":"denied"}}""")]
    public async Task ReadTurnAsync_FailedToolCall_FinishesAsFailed(string item)
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[] { """{"type":"item.completed","item":""" + item + "}", """{"type":"turn.completed"}""" });

        Assert.Equal(3, run.Events.Count);
        Assert.IsType<ToolCallStarted>(run.Events[0]);
        Assert.Equal(new ToolCallFinished(Start, "t:item_1", false), run.Events[1]);
        Assert.Equal(new TurnEnded(Start, TurnOutcome.Completed, null), run.Events[2]);
    }

    [Fact]
    public async Task ReadTurnAsync_ItemCompletedTwice_GivesItsEventsOnce()
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[]
        {
            """{"type":"item.completed","item":{"id":"a","type":"agent_message","text":"Hi."}}""",
            """{"type":"item.completed","item":{"id":"a","type":"agent_message","text":"Hi."}}""",
            """{"type":"item.started","item":{"id":"c","type":"command_execution","command":"dir","status":"in_progress"}}""",
            """{"type":"item.completed","item":{"id":"c","type":"command_execution","command":"dir","status":"completed","exit_code":0}}""",
            """{"type":"item.completed","item":{"id":"c","type":"command_execution","command":"dir","status":"completed","exit_code":0}}""",
            """{"type":"turn.completed"}""",
        });

        Assert.Equal(
            new HistoryEvent[]
            {
                new AgentAnswered(Start, "Hi."),
                new ToolCallStarted(Start, "t:c", "Shell", "dir"),
                new ToolCallFinished(Start, "t:c", true),
                new TurnEnded(Start, TurnOutcome.Completed, null),
            },
            run.Events);
    }

    [Fact]
    public async Task ReadTurnAsync_SkipsLinesItDoesNotUse()
    {
        using var conversation = NewConversation();
        var run = await ReadTurn(conversation, new[]
        {
            "not json",
            "[]",
            """{"type":"turn.started"}""",
            """{"type":"item.completed","item":{"id":"r","type":"reasoning","text":"Thinking."}}""",
            """{"type":"item.completed","item":{"id":"e","type":"error","message":"A warning."}}""",
            """{"type":"item.updated","item":{"id":"t","type":"todo_list","items":[]}}""",
            """{"type":"item.completed","item":{"id":"m","type":"agent_message","text":"  "}}""",
            """{"type":"turn.completed"}""",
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
    [InlineData(@"""C:\\WINDOWS\\System32\\WindowsPowerShell\\v1.0\\powershell.exe"" -Command 'Get-ChildItem -Force | Select-Object Mode, Name'", "Get-ChildItem -Force | Select-Object Mode, Name")]
    [InlineData(@"""C:\\Program Files\\PowerShell\\7\\pwsh.exe"" -NoProfile -Command 'Write-Output ''hi'''", "Write-Output 'hi'")]
    [InlineData("powershell.exe -Command Get-Date", "Get-Date")]
    [InlineData("/bin/bash -lc 'ls -la'", "ls -la")]
    [InlineData(@"bash -c ""echo hi""", "echo hi")]
    [InlineData("git status", "git status")]
    public void Command_ShellInvocation_GivesTheCommandInside(string command, string expected)
    {
        Assert.Equal(expected, CodexConversation.Command(command));
    }

    [Fact]
    public void Summary_LongCommand_IsCutTo80Characters()
    {
        var item = new JsonObject
        {
            ["type"] = "command_execution",
            ["command"] = "powershell.exe -Command '" + new string('x', 100) + "'",
        };

        Assert.Equal(new string('x', 79) + "…", CodexConversation.Summary(item));
    }

    [Theory]
    [InlineData(
        "read-only",
        "exec --json --skip-git-repo-check --sandbox read-only -",
        "exec --sandbox read-only resume 019b2c3d-4e5f-7a6b-8c9d-0e1f2a3b4c5d --json --skip-git-repo-check -")]
    [InlineData(
        "workspace-write",
        "exec --json --skip-git-repo-check --sandbox workspace-write -",
        "exec --sandbox workspace-write resume 019b2c3d-4e5f-7a6b-8c9d-0e1f2a3b4c5d --json --skip-git-repo-check -")]
    [InlineData(
        "full-access",
        "exec --json --skip-git-repo-check --dangerously-bypass-approvals-and-sandbox -",
        "exec --dangerously-bypass-approvals-and-sandbox resume 019b2c3d-4e5f-7a6b-8c9d-0e1f2a3b4c5d --json --skip-git-repo-check -")]
    public void Arguments_EachPermissionOption_FirstTurnAndLaterTurn(string permissionId, string firstTurn, string laterTurn)
    {
        var permission = new CodexProvider(TimeProvider.System, NullLogger<CodexProvider>.Instance).PermissionOptions
            .Single(option => option.Id == permissionId);

        Assert.Equal(firstTurn.Split(' '), CodexConversation.Arguments(permission.Arguments, null));
        Assert.Equal(laterTurn.Split(' '), CodexConversation.Arguments(permission.Arguments, ResumedId));
    }

    [Fact]
    public async Task RunTurn_ExecutableMissing_FailsWithCouldNotStart()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var conversation = new CodexConversation(
            new ProviderLaunch(Path.Combine(temporary.Path, "no-such-codex.exe"), []),
            temporary.Path,
            ReadOnly,
            null,
            new FakeTimeProvider(Start),
            NullLogger.Instance);

        var events = new List<HistoryEvent>();
        await foreach (var turnEvent in conversation.RunTurn("hello", cancellation.Token))
        {
            events.Add(turnEvent);
        }

        var ended = Assert.IsType<TurnEnded>(Assert.Single(events));
        Assert.Equal(TurnOutcome.Failed, ended.Outcome);
        Assert.NotNull(ended.Error);
        Assert.StartsWith("Could not start Codex: ", ended.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RunTurn_StandInCodex_SendsTheTextOnStdinAndResumesOnTheNextTurn()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(30));
        var launch = StandInCodex(
            temporary,
            [
                """{"type":"thread.started","thread_id":"thread-1"}""",
                """{"type":"item.started","item":{"id":"item_1","type":"command_execution","command":"dir","status":"in_progress"}}""",
                """{"type":"item.completed","item":{"id":"item_1","type":"command_execution","command":"dir","status":"completed","exit_code":0}}""",
                """{"type":"item.completed","item":{"id":"item_2","type":"agent_message","text":"caf\u00e9 \u2713"}}""",
                """{"type":"turn.completed"}""",
            ]);
        using var conversation = new CodexConversation(launch, temporary.Path, ReadOnly, null, TimeProvider.System, NullLogger.Instance);

        var first = await RunTurnEvents(conversation, "Me (typed): héllo", cancellation.Token);
        Assert.Equal("thread-1", conversation.Id);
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
            new[]
            {
                "exec --json --skip-git-repo-check --sandbox read-only -",
                "exec --sandbox read-only resume thread-1 --json --skip-git-repo-check -",
            },
            File.ReadAllLines(Path.Combine(temporary.Path, "arguments.txt")));
        Assert.Equal("Me (typed): héllo\nsecond\n", File.ReadAllText(Path.Combine(temporary.Path, "stdin.txt"), Encoding.UTF8));
    }

    [Fact]
    public async Task RunTurn_Stopped_KillsCodexAndFinishesTheRunningCommandAsFailed()
    {
        using var temporary = new TemporaryDirectory();
        var launch = StandInCodex(
            temporary,
            [
                """{"type":"thread.started","thread_id":"thread-1"}""",
                """{"type":"item.started","item":{"id":"item_1","type":"command_execution","command":"Start-Sleep -Seconds 60","status":"in_progress"}}""",
            ],
            "Start-Sleep -Seconds 60");
        using var conversation = new CodexConversation(launch, temporary.Path, ReadOnly, null, new FakeTimeProvider(Start), NullLogger.Instance);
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
    public async Task RunTurn_CodexStillRunningAfterItsTurn_IsKilledAfterFiveSeconds()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        cancellation.CancelAfter(TimeSpan.FromSeconds(30));
        var launch = StandInCodex(
            temporary,
            [
                """{"type":"thread.started","thread_id":"thread-1"}""",
                """{"type":"turn.completed"}""",
            ],
            "Start-Sleep -Seconds 60");
        var time = new FakeTimeProvider(Start);
        using var conversation = new CodexConversation(launch, temporary.Path, ReadOnly, null, time, NullLogger.Instance);
        var turn = conversation.RunTurn("hello", cancellation.Token).GetAsyncEnumerator(cancellation.Token);

        Assert.True(await turn.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));
        Assert.Equal(new TurnEnded(Start, TurnOutcome.Completed, null), turn.Current);

        // The TurnEnded comes first. The conversation then waits for Codex to exit, and kills it once five seconds of fake time have passed.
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

    // Writes codex.ps1 into the folder, printing each output line and then running lastLine, if there is one. The launch runs it from the
    // folder, which the tests pass as the conversation's directory. It isn't run with -File: Windows PowerShell rejects the bare "-"
    // that ends a Turn's arguments when it follows -File.
    private static ProviderLaunch StandInCodex(TemporaryDirectory temporary, IEnumerable<string> output, string? lastLine = null)
    {
        var lines = new List<string>(ScriptPrelude);
        lines.AddRange(output.Select(line => $"[Console]::Out.WriteLine('{line.Replace("'", "''")}')"));
        if (lastLine is not null)
        {
            lines.Add(lastLine);
        }

        File.WriteAllLines(Path.Combine(temporary.Path, "codex.ps1"), lines, Encoding.ASCII);
        return new ProviderLaunch(
            PathSearch.Find("pwsh") ?? "powershell.exe",
            ["-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-Command", @"& ./codex.ps1"]);
    }

    private static async Task<List<HistoryEvent>> RunTurnEvents(CodexConversation conversation, string text, CancellationToken cancellationToken)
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

    private static CodexConversation NewConversation(string? conversationId = null, TimeProvider? time = null) =>
        new(new ProviderLaunch("codex", []), Path.GetTempPath(), ReadOnly, conversationId, time ?? new FakeTimeProvider(Start), NullLogger.Instance);

    private static string[] Recording(string name) => File.ReadAllLines(Path.Combine(AppContext.BaseDirectory, "Recordings", name));

    private static Task<TurnRun> ReadTurn(CodexConversation conversation, IEnumerable<string> lines, string? lastErrorLine = null)
    {
        var input = Channel.CreateUnbounded<string>();
        foreach (var line in lines)
        {
            input.Writer.TryWrite(line);
        }

        input.Writer.Complete();
        return ReadTurnFrom(conversation, input.Reader, lastErrorLine, TestContext.Current.CancellationToken);
    }

    // Runs ReadTurnAsync over the lines, and returns what it ended with, what it wrote to events and how often it killed Codex.
    private static async Task<TurnRun> ReadTurnFrom(
        CodexConversation conversation, ChannelReader<string> lines, string? lastErrorLine, CancellationToken cancellationToken)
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
