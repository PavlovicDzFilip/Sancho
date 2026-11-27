using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

public class UtteranceRoutingTests
{
    private static Orchestrator Create(AgentService? agent, CliArgs args) =>
        new(null!, null!, args, agent, new Display(), new MicLevelMonitor(),
            NullLogger<Orchestrator>.Instance);

    // The queue is owned by the orchestrator and intentionally not exposed;
    // reflect through it just as AgentStatusDisplayTests reflects into the
    // event consumer.
    private static AgentInputQueue QueueOf(Orchestrator orchestrator) =>
        (AgentInputQueue)typeof(Orchestrator)
            .GetField("_inputQueue", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(orchestrator)!;

    [Fact]
    public async Task AgentModeSubmitEnqueuesAndFlushes()
    {
        var agent = new DummyAgentService();
        var orchestrator = Create(agent, CliArgs.Parse([]));
        var queue = QueueOf(orchestrator);
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var events = agent.RunAsync(lifetime.Token).GetAsyncEnumerator(lifetime.Token);

        Assert.True(await events.MoveNextAsync());
        Assert.IsType<AgentEvent.Ready>(events.Current);

        queue.MarkReady();
        orchestrator.Submit("hello", Speaker.Me);

        Assert.True(await events.MoveNextAsync());
        Assert.IsType<AgentEvent.TurnStart>(events.Current);
        Assert.True(await events.MoveNextAsync());
        Assert.Equal("hello", Assert.IsType<AgentEvent.AssistantText>(events.Current).Text);
        Assert.Empty(queue.Snapshot());
    }

    [Fact]
    public void NotesModeAppendsThroughNotesFileAndNeverQueues()
    {
        var orchestrator = Create(null, CliArgs.Parse(["--notes"]));
        var path = Path.Combine(Path.GetTempPath(), "sancho-typed-notes-" + Guid.NewGuid() + ".md");
        try
        {
            using (orchestrator.OpenNotes(path))
                orchestrator.Submit("typed", Speaker.Me);

            Assert.Equal(new[] { "typed" }, File.ReadAllLines(path));
            Assert.Empty(QueueOf(orchestrator).Snapshot());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void TypedMessageEnqueuesWithoutAnyTranscriptionService()
    {
        // Null transcription/audio (never touched here); the agent is not yet
        // ready, so the message stays pending in the same queue speech uses.
        var agent = new DummyAgentService();
        var orchestrator = Create(agent, CliArgs.Parse([]));

        orchestrator.Submit("typed", Speaker.Me);

        Assert.Equal(
            new[] { "typed" },
            QueueOf(orchestrator).Snapshot().Select(u => u.Text).ToArray());
    }

    [Fact]
    public void MeetingAttributeMarksTypedAsMe()
    {
        Assert.Equal("Me: hello", Orchestrator.AttributeLine("hello", Speaker.Me, meetingMode: true));
    }

    [Fact]
    public void MeetingAttributeLeavesOthersUnchanged()
    {
        Assert.Equal("Others: hello", Orchestrator.AttributeLine("hello", Speaker.Others, meetingMode: true));
        Assert.Equal("hello", Orchestrator.AttributeLine("hello", Speaker.Me, meetingMode: false));
    }
}
