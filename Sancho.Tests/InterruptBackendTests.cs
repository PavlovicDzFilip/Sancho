using System.Diagnostics;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Each backend abandons only the in-flight turn and keeps the conversation:
/// Claude issues a stream-json control request on the live process, the
/// one-shot backends kill that turn's process tree and resume by session id.
/// </summary>
[Collection("Console capture")]
public class InterruptBackendTests
{
    private static string Host => Path.Combine(AppContext.BaseDirectory, "process-test-host", "Sancho.ProcessTestHost.dll");

    private static AgentLaunchOptions Options(string workingDirectory, params string[] arguments) => new()
    {
        Executable = "dotnet",
        WorkingDirectory = workingDirectory,
        Instructions = "test instructions",
        PrefixArguments = new[] { Host }.Concat(arguments).ToArray()
    };

    private static AgentService Create(string backend, AgentLaunchOptions options) => backend switch
    {
        "claude" => new ClaudeCodeAgentService("unused", null, null, NullLogger<ClaudeCodeAgentService>.Instance, options),
        "cursor" => new CursorAgentService(null, NullLogger<CursorAgentService>.Instance, options),
        "codex" => new CodexAgentService(null, NullLogger<CodexAgentService>.Instance, options),
        _ => new HermesAgentService(null, NullLogger<HermesAgentService>.Instance, options)
    };

    private static string AssistantText(string text) => JsonSerializer.Serialize(
        new { type = "assistant", message = new { content = new[] { new { type = "text", text } } } });

    private sealed record Spec(string IdEvent, string TextEvent, string Completion, string ResumeFlag, string ResumeId);

    private static Spec ForBackend(string backend) => backend switch
    {
        "cursor" => new Spec(
            "{\"type\":\"system\",\"session_id\":\"cursor-session\"}",
            "{\"type\":\"assistant\",\"session_id\":\"cursor-session\",\"message\":{\"content\":[{\"type\":\"text\",\"text\":\"partial reply\"}]}}",
            "{\"type\":\"result\",\"subtype\":\"success\",\"session_id\":\"cursor-session\",\"result\":\"done\"}",
            "--resume", "cursor-session"),
        "codex" => new Spec(
            "{\"type\":\"thread.started\",\"thread_id\":\"thread-123\"}",
            "{\"type\":\"item.completed\",\"item\":{\"id\":\"m1\",\"type\":\"agent_message\",\"text\":\"partial reply\"}}",
            "{\"type\":\"turn.completed\"}",
            "resume", "thread-123"),
        "hermes" => new Spec(
            "{\"type\":\"system\",\"session_id\":\"20261003_120000_abcd12\"}",
            "{\"type\":\"text\",\"text\":\"partial reply\"}",
            "{\"type\":\"result\",\"exit_code\":0,\"session_id\":\"20261003_120000_abcd12\"}",
            "--resume", "20261003_120000_abcd12"),
        _ => throw new ArgumentOutOfRangeException(nameof(backend))
    };

    [Theory]
    [InlineData("claude")]
    [InlineData("cursor")]
    [InlineData("codex")]
    [InlineData("hermes")]
    public async Task InterruptAbandonsOnlyTheTurnAndTheNextTurnResumesTheSameSession(string backend)
    {
        var directory = NewDirectory("interrupt-" + backend);
        var script = Path.Combine(directory, "script.jsonl");
        var capture = Path.Combine(directory, "capture.json");
        var input = Path.Combine(directory, "input.jsonl");
        var gate = Path.Combine(directory, "gate.marker");
        var interruptCapture = Path.Combine(directory, "interrupt.jsonl");
        var pidFile = Path.Combine(directory, "pid");
        try
        {
            var steps = new List<object>();
            void Step(string kind, string value) => steps.Add(new { kind, value });

            if (backend == "claude")
            {
                Step("capture", capture);
                Step("pid", pidFile);
                Step("read", input);
                Step("stdout", AssistantText("partial reply"));
                Step("interrupt", interruptCapture);
                Step("stdout", "{\"type\":\"result\",\"subtype\":\"error_during_execution\",\"is_error\":true,\"errors\":[\"interrupted\"]}");
                Step("read", input);
                Step("stdout", AssistantText("second reply"));
                Step("stdout", "{\"type\":\"result\",\"subtype\":\"success\"}");
                Step("delay", "60000");
            }
            else
            {
                var spec = ForBackend(backend);
                Step("capture", capture);
                if (backend == "codex") Step("read", input);
                Step("stdout", spec.IdEvent);
                Step("stdout", spec.TextEvent);
                Step("gate", gate);
                Step("stdout", spec.Completion);
            }

            await WriteScriptAsync(script, steps);
            var agent = Create(backend, Options(directory, "script", script));

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var events = new List<AgentEvent>();
            var stream = agent.RunAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
            try
            {
                var sent = 0;
                var interrupted = false;
                while (await stream.MoveNextAsync())
                {
                    var evt = stream.Current;
                    events.Add(evt);

                    if (evt is AgentEvent.Error error)
                        Assert.Fail($"{backend}: {error.Message}");

                    // Claude emits text per event; the one-shot backends buffer
                    // their text until the turn ends, so each is interrupted by
                    // its own signal: Claude on the partial reply, the others once
                    // the turn has started and the script has reached the gate.
                    if (!interrupted && backend == "claude"
                        && evt is AgentEvent.AssistantText { Text: "partial reply" })
                    {
                        Assert.True(agent.Interrupt());
                        interrupted = true;
                    }
                    else if (!interrupted && backend != "claude" && evt is AgentEvent.TurnStart)
                    {
                        // The first turn blocks at the gate; wait for its marker so
                        // the second launch can pass, then abandon the turn.
                        await WaitForFileAsync(gate, timeout.Token);
                        Assert.True(agent.Interrupt());
                        interrupted = true;
                    }

                    if (evt is AgentEvent.Ready)
                    {
                        if (sent == 0)
                        {
                            sent = 1;
                            agent.Send("sentence one");
                        }
                        else if (interrupted && sent == 1)
                        {
                            sent = 2;
                            agent.Send("sentence two");
                        }
                    }

                    if (evt is AgentEvent.TurnComplete)
                        break;
                }

                Assert.Single(events.OfType<AgentEvent.TurnInterrupted>());
                Assert.Single(events.OfType<AgentEvent.TurnComplete>());
                Assert.Equal(2, events.OfType<AgentEvent.TurnStart>().Count());
                Assert.DoesNotContain(events, e => e is AgentEvent.Error);

                if (backend == "claude")
                {
                    var pid = await ReadPublishedPidAsync(pidFile, timeout.Token);
                    Assert.True(IsRunning(pid), "the interrupted Claude process must still be running");
                    Assert.Contains("\"subtype\":\"interrupt\"",
                        await File.ReadAllTextAsync(interruptCapture, timeout.Token));
                }
                else
                {
                    var spec = ForBackend(backend);
                    var arguments = await ReadArgumentsAsync(capture, timeout.Token);
                    Assert.Contains(spec.ResumeFlag, arguments);
                    Assert.Contains(spec.ResumeId, arguments);
                }
            }
            finally
            {
                await stream.DisposeAsync();
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("cursor")]
    [InlineData("codex")]
    [InlineData("hermes")]
    public async Task InterruptStopsTheCommandTheTurnStarted(string backend)
    {
        var directory = NewDirectory("interrupt-command-" + backend);
        var script = Path.Combine(directory, "script.jsonl");
        var input = Path.Combine(directory, "input.jsonl");
        var gate = Path.Combine(directory, "gate.marker");
        var childPidFile = Path.Combine(directory, "child.pid");
        try
        {
            var spec = ForBackend(backend);
            var steps = new List<object>();
            void Step(string kind, string value) => steps.Add(new { kind, value });
            Step("capture", Path.Combine(directory, "capture.json"));
            if (backend == "codex") Step("read", input);
            Step("stdout", spec.IdEvent);
            Step("stdout", spec.TextEvent);
            Step("child", childPidFile);
            Step("gate", gate);

            await WriteScriptAsync(script, steps);
            var agent = Create(backend, Options(directory, "script", script));

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var events = new List<AgentEvent>();
            var interrupted = false;
            var childPid = 0;
            var stream = agent.RunAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
            try
            {
                while (await stream.MoveNextAsync())
                {
                    var evt = stream.Current;
                    events.Add(evt);
                    if (evt is AgentEvent.Error error)
                        Assert.Fail(error.Message);
                    if (evt is AgentEvent.Ready) agent.Send("sentence one");
                    if (evt is AgentEvent.TurnStart && !interrupted)
                    {
                        // Wait until the turn has launched its child command, then
                        // interrupt; the child must die with the turn's process tree.
                        childPid = await ReadPublishedPidAsync(childPidFile, timeout.Token);
                        Assert.True(agent.Interrupt());
                        interrupted = true;
                    }
                    if (evt is AgentEvent.TurnInterrupted)
                        break;
                }
            }
            finally
            {
                await stream.DisposeAsync();
            }

            Assert.True(interrupted);
            Assert.Contains(events, e => e is AgentEvent.TurnInterrupted);
            Assert.DoesNotContain(events, e => e is AgentEvent.Error);

            var deadline = Stopwatch.StartNew();
            while (IsRunning(childPid) && deadline.Elapsed < TimeSpan.FromSeconds(5))
                await Task.Delay(20, timeout.Token);
            Assert.False(IsRunning(childPid), $"child {childPid} survived the turn interrupt");
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("cursor")]
    [InlineData("codex")]
    [InlineData("hermes")]
    public async Task InterruptBeforeSessionIdStartsFreshOnTheNextTurn(string backend)
    {
        var directory = NewDirectory("interrupt-fresh-" + backend);
        var script = Path.Combine(directory, "script.jsonl");
        var capture = Path.Combine(directory, "capture.json");
        var input = Path.Combine(directory, "input.jsonl");
        var gate = Path.Combine(directory, "gate.marker");
        try
        {
            var spec = ForBackend(backend);
            var steps = new List<object>();
            void Step(string kind, string value) => steps.Add(new { kind, value });
            Step("capture", capture);
            if (backend == "codex") Step("read", input);
            Step("gate", gate); // block before any session id is reported
            Step("stdout", spec.IdEvent);
            Step("stdout", spec.TextEvent);
            Step("stdout", spec.Completion);

            await WriteScriptAsync(script, steps);
            var agent = Create(backend, Options(directory, "script", script));

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var events = new List<AgentEvent>();
            var sent = 0;
            var interrupted = false;
            var stream = agent.RunAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
            try
            {
                while (await stream.MoveNextAsync())
                {
                    var evt = stream.Current;
                    events.Add(evt);
                    if (evt is AgentEvent.Error error)
                        Assert.Fail($"{backend}: {error.Message}");
                    if (evt is AgentEvent.TurnStart && sent == 1 && !interrupted)
                    {
                        // The first turn's process is blocked at the gate; wait for
                        // the marker so the second launch passes it.
                        await WaitForFileAsync(gate, timeout.Token);
                        Assert.True(agent.Interrupt());
                        interrupted = true;
                    }

                    if (evt is AgentEvent.Ready)
                    {
                        if (sent == 0)
                        {
                            sent = 1;
                            agent.Send("sentence one");
                        }
                        else if (interrupted && sent == 1)
                        {
                            sent = 2;
                            agent.Send("sentence two");
                        }
                    }

                    if (evt is AgentEvent.TurnComplete)
                        break;
                }
            }
            finally
            {
                await stream.DisposeAsync();
            }

            Assert.Contains(events, e => e is AgentEvent.TurnInterrupted);
            Assert.Contains(events, e => e is AgentEvent.TurnComplete);
            Assert.DoesNotContain(events, e => e is AgentEvent.Error);

            // Turn one never reported an id, so the second launch starts fresh.
            var arguments = await ReadArgumentsAsync(capture, timeout.Token);
            Assert.DoesNotContain("--resume", arguments);
            Assert.DoesNotContain("resume", arguments);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Theory]
    [InlineData("claude")]
    [InlineData("cursor")]
    [InlineData("codex")]
    [InlineData("hermes")]
    public async Task InterruptWhileIdleReturnsFalseAndKeepsTheStreamAlive(string backend)
    {
        var directory = NewDirectory("interrupt-idle-" + backend);
        var script = Path.Combine(directory, "script.jsonl");
        var input = Path.Combine(directory, "input.jsonl");
        try
        {
            var steps = new List<object>();
            void Step(string kind, string value) => steps.Add(new { kind, value });
            Step("capture", Path.Combine(directory, "capture.json"));
            if (backend == "claude")
            {
                Step("read", input);
                Step("stdout", "{\"type\":\"result\",\"subtype\":\"success\"}");
                Step("delay", "60000");
            }
            else
            {
                var spec = ForBackend(backend);
                if (backend == "codex") Step("read", input);
                Step("stdout", spec.IdEvent);
                Step("stdout", spec.Completion);
            }

            await WriteScriptAsync(script, steps);
            var agent = Create(backend, Options(directory, "script", script));

            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(25));
            var events = new List<AgentEvent>();
            var sent = false;
            var stream = agent.RunAsync(timeout.Token).GetAsyncEnumerator(timeout.Token);
            try
            {
                while (await stream.MoveNextAsync())
                {
                    var evt = stream.Current;
                    events.Add(evt);
                    if (evt is AgentEvent.Error error)
                        Assert.Fail(error.Message);
                    if (evt is AgentEvent.Ready && !sent)
                    {
                        Assert.False(agent.Interrupt());
                        sent = true;
                        agent.Send("sentence one");
                    }
                    if (evt is AgentEvent.TurnComplete)
                        break;
                }
            }
            finally
            {
                await stream.DisposeAsync();
            }

            Assert.True(sent);
            Assert.Contains(events, e => e is AgentEvent.TurnComplete);
            Assert.DoesNotContain(events, e => e is AgentEvent.Error);
        }
        finally { Directory.Delete(directory, true); }
    }

    [Fact]
    public async Task HermesBufferedReplyFlushedOnInterruptIsSuppressed()
    {
        var directory = NewDirectory("hermes-buffered-interrupt");
        var script = Path.Combine(directory, "script.jsonl");
        var gate = Path.Combine(directory, "gate.marker");
        try
        {
            var steps = new List<object>();
            void Step(string kind, string value) => steps.Add(new { kind, value });
            // A pure text delta with no following tool/result stays buffered in
            // Hermes and is flushed only from the turn's cancellation cleanup,
            // i.e. after the orchestrator has begun suppressing the abandoned
            // turn. The delay lets Hermes drain the line into its buffer first.
            Step("stdout", "{\"type\":\"system\",\"session_id\":\"20261003_120000_abcd12\"}");
            Step("stdout", "{\"type\":\"text\",\"text\":\"buffered partial reply\"}");
            Step("delay", "500");
            Step("gate", gate);

            await WriteScriptAsync(script, steps);
            var agent = new HermesAgentService(null, NullLogger<HermesAgentService>.Instance,
                Options(directory, "script", script));

            var previousOut = System.Console.Out;
            var captured = new StringWriter();
            System.Console.SetOut(captured);
            try
            {
                using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(25));
                var orchestrator = new Orchestrator(
                    audioSourceFactory: null!,
                    transcriptionService: null!,
                    cliArgs: CliArgs.Parse([]),
                    agentService: agent,
                    display: new Display(),
                    micMonitor: new AudioLevelMonitor(),
                    logger: NullLogger<Orchestrator>.Instance);
                orchestrator.Clock = () => 0;

                var consume = orchestrator.ConsumeAgentEventsAsync(agent.RunAsync(lifetime.Token), lifetime);

                await SendWhenReadyAsync(agent, "sentence one", lifetime.Token);
                await WaitForFileAsync(gate, lifetime.Token);
                Assert.True(orchestrator.HandleKey(CtrlC));

                await WaitUntilAsync(() => captured.ToString().Contains("⏹ Interrupted"), lifetime.Token);

                var history = captured.ToString();
                Assert.Contains("⏹ Interrupted", history);
                Assert.DoesNotContain("buffered partial reply", history);

                await lifetime.CancelAsync();
                await consume;
            }
            finally
            {
                System.Console.SetOut(previousOut);
            }
        }
        finally { Directory.Delete(directory, true); }
    }

    // ── Helpers ────────────────────────────────────────────────────

    private static readonly ConsoleKeyInfo CtrlC =
        new('\u0003', ConsoleKey.C, shift: false, alt: false, control: true);

    private static async Task SendWhenReadyAsync(AgentService agent, string sentence, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                agent.Send(sentence);
                return;
            }
            catch (InvalidOperationException)
            {
                await Task.Delay(20, ct);
            }
        }
    }

    private static async Task WaitUntilAsync(Func<bool> condition, CancellationToken ct)
    {
        while (!condition())
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(10, ct);
        }
    }

    private static string NewDirectory(string prefix)
    {
        var directory = Path.Combine(Path.GetTempPath(), "sancho-" + prefix + "-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        return directory;
    }

    private static Task WriteScriptAsync(string path, IEnumerable<object> steps) =>
        File.WriteAllLinesAsync(path, steps.Select(step => JsonSerializer.Serialize(step)), TestContext.Current.CancellationToken);

    private static async Task<string[]> ReadArgumentsAsync(string capture, CancellationToken ct)
    {
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(capture, ct));
        return document.RootElement.GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToArray();
    }

    private static async Task<int> ReadPublishedPidAsync(string path, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                if (File.Exists(path)
                    && int.TryParse(await File.ReadAllTextAsync(path, ct), out var pid) && pid > 0)
                    return pid;
            }
            catch (IOException) { } // the writer can briefly hold an exclusive file handle
            await Task.Delay(20, ct);
        }
    }

    private static async Task WaitForFileAsync(string path, CancellationToken ct)
    {
        while (!File.Exists(path))
        {
            ct.ThrowIfCancellationRequested();
            await Task.Delay(20, ct);
        }
    }

    private static bool IsRunning(int pid)
    {
        try { using var process = Process.GetProcessById(pid); return !process.HasExited; }
        catch (ArgumentException) { return false; }
    }
}
