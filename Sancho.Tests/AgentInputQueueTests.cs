using Sancho.Console.Orchestration;
using Sancho.Console.Agents;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.Json;
using Xunit;

namespace Sancho.Tests;

public class AgentInputQueueTests
{
    [Fact]
    public void SpeechCapDropsOldestSpeechAndReportsOnlyOnceUntilReady()
    {
        var queue = new AgentInputQueue();
        for (var index = 0; index < AgentInputQueue.SpeechCapacity; index++)
            Assert.Equal(SpeechEnqueueResult.Accepted, queue.AddSpeech($"speech {index}", fromMic: true));

        Assert.Equal(SpeechEnqueueResult.DroppedOldestSpeech, queue.AddSpeech("speech 100", fromMic: false));
        Assert.Equal(SpeechEnqueueResult.Accepted, queue.AddSpeech("speech 101", fromMic: true));
        Assert.Equal("speech 2", queue.Snapshot()[0].Text);

        queue.MarkReady();
        queue.TrySend(_ => { });
        Assert.Equal(SpeechEnqueueResult.Accepted, queue.AddSpeech("new episode", fromMic: true));
    }

    [Fact]
    public void TypedItemsAreNotDroppedWhenSpeechQueueIsFull()
    {
        var queue = new AgentInputQueue();
        for (var index = 0; index < AgentInputQueue.SpeechCapacity; index++)
            queue.AddSpeech($"speech {index}", fromMic: true);

        Assert.True(queue.AddTyped("typed"));
        Assert.Equal(SpeechEnqueueResult.DroppedOldestSpeech, queue.AddSpeech("overflow", fromMic: true));
        Assert.Contains(queue.Snapshot(), item => item is QueuedItem.Typed { Text: "typed", FromMic: true });
    }

    [Fact]
    public void TypedCommitUsesAnIndependentPrioritizedSend()
    {
        var queue = new AgentInputQueue();
        queue.AddSpeech("speech awaiting hold", fromMic: true);
        queue.AddTyped("typed commit");
        queue.MarkReady();

        Assert.True(queue.TrySendTyped(_ => { }) is not null);
        Assert.Equal("speech awaiting hold", queue.Snapshot().Single().Text);
        Assert.Null(queue.TrySend(_ => Assert.Fail("speech must remain pending")));
    }

    [Fact]
    public void TypedOnlyQueueHasNoSpeechCapacityLimit()
    {
        var queue = new AgentInputQueue();
        for (var index = 0; index < AgentInputQueue.SpeechCapacity + 1; index++)
            Assert.True(queue.AddTyped($"typed {index}"));

        Assert.Equal(AgentInputQueue.SpeechCapacity + 1, queue.Snapshot().Length);
    }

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
        queue.Add("first spoken request");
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
                    queue.Add("follow up one");
                    queue.Add("follow up two");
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
    public void AddWhileLiveIsAccepted()
    {
        var queue = new AgentInputQueue();

        Assert.True(queue.Add("accepted"));

        Assert.Equal(new[] { "accepted" }, queue.Snapshot().Select(line => line.Text));
    }

    [Fact]
    public void AddAfterStopIsRefused()
    {
        var queue = new AgentInputQueue();
        queue.Add("pending request");
        queue.Stop();

        Assert.False(queue.Add("refused"));
        Assert.False(queue.Add("refused too"));

        Assert.Equal(new[] { "pending request" }, queue.Snapshot().Select(line => line.Text));
    }

    [Fact]
    public void SpeechDuringBusyTurnBatchesIntoExactlyOneNextTurn()
    {
        var queue = new AgentInputQueue();
        var sent = new List<string>();
        queue.Add("first task");
        Assert.Null(queue.TrySend(sent.Add));
        queue.MarkReady();
        Assert.Equal("first task", queue.TrySend(sent.Add)!.Single().Text);
        queue.Add("follow up one");
        queue.Add("follow up two");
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
    public void RejectedSendRetainsSpeechAndRequiresFreshReady()
    {
        var queue = new AgentInputQueue();
        queue.Add("keep this request");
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
        queue.Add("pending request");
        queue.Stop();
        queue.MarkReady();
        queue.Add("speech after capture stopped");
        Assert.Null(queue.TrySend(_ => Assert.Fail("stopped backend must not receive input")));
        Assert.Equal(new[] { "pending request" }, queue.Snapshot().Select(line => line.Text));
    }

    [Fact]
    public void VerbatimItemIsSentAloneAndAheadOfSpeechQueuedEarlier()
    {
        var queue = new AgentInputQueue();
        var sent = new List<string>();
        queue.Add("spoken first");
        queue.AddVerbatim("/review");
        queue.MarkReady();

        Assert.Equal("/review", queue.TrySend(sent.Add)!.Single().Text);
        Assert.Equal(new[] { "/review" }, sent);

        // The speech is not dropped or merged: it is the next batch.
        Assert.Null(queue.TrySend(sent.Add));
        queue.MarkReady();
        Assert.Equal(
            new[] { "spoken first" },
            queue.TrySend(sent.Add)!.Select(line => line.Text));
        Assert.Equal(new[] { "/review", "spoken first" }, sent);
    }

    [Fact]
    public void TwoVerbatimItemsAreTwoSeparateSendsInIssueOrder()
    {
        var queue = new AgentInputQueue();
        var sent = new List<string>();
        queue.AddVerbatim("/one");
        queue.AddVerbatim("/two");
        queue.MarkReady();

        Assert.Equal("/one", queue.TrySend(sent.Add)!.Single().Text);
        Assert.Null(queue.TrySend(sent.Add));
        queue.MarkReady();
        Assert.Equal("/two", queue.TrySend(sent.Add)!.Single().Text);

        Assert.Equal(new[] { "/one", "/two" }, sent);
        Assert.Empty(queue.Snapshot());
    }

    [Fact]
    public void SnapshotListsVerbatimBeforePendingToMatchSendOrder()
    {
        var queue = new AgentInputQueue();
        queue.Add("speech");
        queue.AddVerbatim("/cmd");

        Assert.Equal(
            new[] { "/cmd", "speech" },
            queue.Snapshot().Select(line => line.Text));
    }

    [Fact]
    public void AddVerbatimIsRefusedAfterStopAndKeepsTheQueuedItem()
    {
        var queue = new AgentInputQueue();
        queue.AddVerbatim("/queued");
        queue.Stop();

        Assert.False(queue.AddVerbatim("/refused"));
        Assert.Equal(new[] { "/queued" }, queue.Snapshot().Select(line => line.Text));
    }

    [Fact]
    public void RejectedVerbatimSendRetainsItAndRequiresFreshReady()
    {
        var queue = new AgentInputQueue();
        queue.AddVerbatim("/keep this");
        queue.MarkReady();

        Assert.Throws<InvalidOperationException>(
            () => queue.TrySend(_ => throw new InvalidOperationException("closed")));
        Assert.Equal(new[] { "/keep this" }, queue.Snapshot().Select(line => line.Text));
        Assert.Null(queue.TrySend(_ => Assert.Fail("must wait for Ready")));

        queue.MarkReady();
        Assert.Equal("/keep this", queue.TrySend(_ => { })!.Single().Text);
    }
}
