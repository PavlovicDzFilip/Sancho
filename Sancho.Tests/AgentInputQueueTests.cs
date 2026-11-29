using Sancho.Console.Orchestration;
using Sancho.Console.Agents;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Xunit;

namespace Sancho.Tests;

public class AgentInputQueueTests
{
    private static QueuedSpeech Line(string text, long sequence, bool fromMic = true) =>
        new(text, fromMic, sequence);

    [Theory]
    [InlineData("claude")]
    [InlineData("codex")]
    [InlineData("cursor")]
    [InlineData("hermes")]
    public async Task SharedSpeechQueueSendsTwoTurnsThroughRealBackendProcess(string backend)
    {
        var directory = Path.Combine(Path.GetTempPath(), "sancho-voice-" + Guid.NewGuid());
        Directory.CreateDirectory(directory);
        var script = Path.Combine(directory, "script");
        var capture = Path.Combine(directory, "capture");
        var input = Path.Combine(directory, "input");
        var steps = new List<object>();
        void Step(string kind, string value) => steps.Add(new { kind, value });
        Step("capture", capture);
        if (backend is "claude" or "codex") Step("read", input);
        if (backend == "codex") Step("read", input); // stdin closes at EOF; capture the second batched line too
        string result = backend switch
        {
            "claude" => "{\"type\":\"result\",\"subtype\":\"success\"}",
            "codex" => "{\"type\":\"turn.completed\"}",
            "cursor" => "{\"type\":\"result\",\"subtype\":\"success\",\"session_id\":\"voice-test\"}",
            _ => "{\"type\":\"result\",\"exit_code\":0,\"session_id\":\"20261003_120000_abcd1234\"}"
        };
        if (backend == "codex") Step("stdout", "{\"type\":\"thread.started\",\"thread_id\":\"voice-test\"}");
        Step("stdout", result);
        if (backend == "claude")
        {
            Step("read", input);
            Step("stdout", result);
            Step("delay", "60000");
        }
        await File.WriteAllLinesAsync(script, steps.Select(s => JsonSerializer.Serialize(s)), TestContext.Current.CancellationToken);
        var options = new AgentLaunchOptions { Executable = "dotnet", WorkingDirectory = directory, Instructions = "test", PrefixArguments = [Path.Combine(AppContext.BaseDirectory, "process-test-host", "Sancho.ProcessTestHost.dll"), "script", script] };
        AgentService agent = backend switch
        {
            "claude" => new ClaudeCodeAgentService("unused", null, null, NullLogger<ClaudeCodeAgentService>.Instance, options),
            "codex" => new CodexAgentService(null, NullLogger<CodexAgentService>.Instance, options),
            "cursor" => new CursorAgentService(null, NullLogger<CursorAgentService>.Instance, options),
            _ => new HermesAgentService(null, NullLogger<HermesAgentService>.Instance, options)
        };
        var queue = new AgentInputQueue();
        queue.EnqueueUtterances([Line("first spoken request", 1)]);
        var sent = new List<string>();
        var completed = 0;
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        try
        {
            await foreach (var evt in agent.RunAsync(lifetime.Token))
            {
                Assert.False(evt is AgentEvent.Error, evt.ToString());
                if (evt is AgentEvent.TurnComplete) completed++;
                if (evt is AgentEvent.Ready)
                {
                    queue.MarkReady();
                    var batch = queue.TrySend(agent.Send);
                    if (batch is not null)
                        sent.Add(string.Join(Environment.NewLine, batch.Select(line => line.Text)));
                    else if (sent.Count == 2) lifetime.Cancel();
                }
                if (evt is AgentEvent.TurnStart && sent.Count == 1)
                {
                    queue.EnqueueUtterances([Line("follow up one", 2), Line("follow up two", 3)]);
                    Assert.Null(queue.TrySend(agent.Send));
                }
            }
            Assert.Equal(new[] { "first spoken request", "follow up one" + Environment.NewLine + "follow up two" }, sent);
            Assert.Empty(queue.Snapshot());
            Assert.Equal(2, completed);
            var recorded = backend is "claude" or "codex" ? await File.ReadAllTextAsync(input, TestContext.Current.CancellationToken) : await File.ReadAllTextAsync(capture, TestContext.Current.CancellationToken);
            Assert.Contains("follow up one", recorded);
            Assert.Contains("follow up two", recorded);
        }
        finally { queue.Stop(); Directory.Delete(directory, true); }
    }

    [Fact]
    public void SpeechDuringBusyTurnBatchesIntoExactlyOneNextTurn()
    {
        var queue = new AgentInputQueue();
        var sent = new List<string>();
        queue.EnqueueUtterances([Line("first task", 1)]);
        Assert.Null(queue.TrySend(sent.Add));
        queue.MarkReady();
        Assert.Equal("first task", queue.TrySend(sent.Add)!.Single().Text);
        queue.EnqueueUtterances([Line("follow up one", 2), Line("follow up two", 3)]);
        Assert.Null(queue.TrySend(sent.Add));
        Assert.Equal(new[] { "follow up one", "follow up two" }, queue.Snapshot().Select(line => line.Text));
        queue.MarkReady();
        Assert.Equal(
            new[] { "follow up one", "follow up two" },
            queue.TrySend(sent.Add)!.Select(line => line.Text));
        Assert.Null(queue.TrySend(sent.Add));
        Assert.Equal(2, sent.Count);
        Assert.Empty(queue.Snapshot());
    }

    [Fact]
    public void TwoTypedCommitsAreTwoTurns()
    {
        var queue = new AgentInputQueue();
        var sent = new List<string>();
        queue.EnqueueCommit(Line("first", 1));
        queue.EnqueueCommit(Line("second", 2));

        queue.MarkReady();
        Assert.Equal(new[] { "first" }, queue.TrySend(sent.Add)!.Select(line => line.Text));
        queue.MarkReady();
        Assert.Equal(new[] { "second" }, queue.TrySend(sent.Add)!.Select(line => line.Text));

        Assert.Equal(new[] { "first", "second" }, sent);
        Assert.Empty(queue.Snapshot());
    }

    [Fact]
    public void TypedCommitDrainsAheadOfSpokenBatch()
    {
        var queue = new AgentInputQueue();
        var sent = new List<string>();
        queue.EnqueueUtterances([Line("spoken one", 1), Line("spoken two", 2)]);
        queue.EnqueueCommit(Line("typed", 3));

        queue.MarkReady();
        Assert.Equal("typed", Assert.Single(queue.TrySend(sent.Add)!).Text);
        queue.MarkReady();
        Assert.Equal(
            new[] { "spoken one", "spoken two" },
            queue.TrySend(sent.Add)!.Select(line => line.Text));

        Assert.Equal(new[] { "typed", "spoken one" + Environment.NewLine + "spoken two" }, sent);
        Assert.Empty(queue.Snapshot());
    }

    [Fact]
    public void RejectedSendRetainsSpeechAndRequiresFreshReady()
    {
        var queue = new AgentInputQueue();
        queue.EnqueueUtterances([Line("keep this request", 1)]);
        queue.MarkReady();
        Assert.Throws<InvalidOperationException>(() => queue.TrySend(_ => throw new InvalidOperationException("closed")));
        Assert.Equal(new[] { "keep this request" }, queue.Snapshot().Select(line => line.Text));
        Assert.Null(queue.TrySend(_ => Assert.Fail("must wait for Ready")));
        queue.MarkReady();
        Assert.Equal("keep this request", queue.TrySend(_ => { })!.Single().Text);
    }

    [Fact]
    public void ClosedBackendKeepsPendingTranscriptAndCannotResumeSending()
    {
        var queue = new AgentInputQueue();
        queue.EnqueueUtterances([Line("pending request", 1)]);
        queue.Stop();
        queue.MarkReady();
        Assert.False(queue.EnqueueCommit(Line("speech after capture stopped", 2)));
        Assert.Null(queue.TrySend(_ => Assert.Fail("stopped backend must not receive input")));
        Assert.Equal(new[] { "pending request" }, queue.Snapshot().Select(line => line.Text));
    }
}
