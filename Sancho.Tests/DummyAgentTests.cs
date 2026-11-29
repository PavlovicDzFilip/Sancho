using Sancho.Console.Agents;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

public class DummyAgentTests
{
    [Fact]
    public async Task EchoesTwoSpeechTurnsExactlyThroughSharedQueue()
    {
        var agent = new DummyAgentService();
        var queue = new AgentInputQueue();
        queue.EnqueueUtterances([new QueuedSpeech("  first recognized sentence!  ", true, 1)]);
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var events = agent.RunAsync(lifetime.Token).GetAsyncEnumerator(lifetime.Token);
        var replies = new List<string>();
        var completed = 0;
        var sent = 0;
        while (await events.MoveNextAsync())
        {
            switch (events.Current)
            {
                case AgentEvent.Ready:
                    if (completed == 2)
                    {
                        Assert.Equal(new[] { "  first recognized sentence!  ", "follow up one" + Environment.NewLine + "follow up two" }, replies);
                        Assert.Empty(queue.Snapshot());
                        return;
                    }
                    queue.MarkReady();
                    Assert.NotNull(queue.TrySend(agent.Send));
                    sent++;
                    Assert.Throws<InvalidOperationException>(() => agent.Send("must not overlap"));
                    break;
                case AgentEvent.TurnStart when sent == 1:
                    queue.EnqueueUtterances(
                        [new QueuedSpeech("follow up one", true, 2), new QueuedSpeech("follow up two", true, 3)]);
                    Assert.Null(queue.TrySend(agent.Send));
                    break;
                case AgentEvent.AssistantText(var text): replies.Add(text); break;
                case AgentEvent.TurnComplete: completed++; break;
                case AgentEvent.Error(var message): Assert.Fail(message); break;
            }
        }
        Assert.Fail("Dummy assistant stopped before completing both speech turns.");
    }

    [Fact]
    public async Task InterruptStopsTheActiveTurnAndEchoesTheNext()
    {
        var agent = new DummyAgentService { TurnDelay = TimeSpan.FromSeconds(30) };
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var events = agent.RunAsync(lifetime.Token).GetAsyncEnumerator(lifetime.Token);

        Assert.True(await events.MoveNextAsync());
        Assert.IsType<AgentEvent.Ready>(events.Current);
        Assert.False(agent.Interrupt()); // idle: nothing to interrupt

        agent.Send("first");
        Assert.True(await events.MoveNextAsync());
        Assert.IsType<AgentEvent.TurnStart>(events.Current);
        Assert.True(await events.MoveNextAsync());
        Assert.Equal("first", Assert.IsType<AgentEvent.AssistantText>(events.Current).Text);

        Assert.True(agent.Interrupt());
        Assert.True(await events.MoveNextAsync());
        Assert.IsType<AgentEvent.TurnInterrupted>(events.Current);
        Assert.True(await events.MoveNextAsync());
        Assert.IsType<AgentEvent.Ready>(events.Current);

        agent.Send("second");
        Assert.True(await events.MoveNextAsync());
        Assert.IsType<AgentEvent.TurnStart>(events.Current);
        Assert.True(await events.MoveNextAsync());
        Assert.Equal("second", Assert.IsType<AgentEvent.AssistantText>(events.Current).Text);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancellationOrDisposalStopsAcceptingInput(bool cancel)
    {
        var agent = new DummyAgentService();
        Assert.Throws<InvalidOperationException>(() => agent.Send("before startup"));
        using var lifetime = new CancellationTokenSource();
        var events = agent.RunAsync(lifetime.Token).GetAsyncEnumerator(lifetime.Token);
        Assert.True(await events.MoveNextAsync());
        Assert.IsType<AgentEvent.Ready>(events.Current);
        if (cancel)
        {
            lifetime.Cancel();
            Assert.Throws<InvalidOperationException>(() => agent.Send("after cancellation"));
            await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await events.MoveNextAsync());
        }
        await events.DisposeAsync();
        Assert.Throws<InvalidOperationException>(() => agent.Send("after shutdown"));
        Assert.False(agent.ContinueSession);
        Assert.Empty(agent.ListSessions("unused"));
        Assert.Empty(agent.GetSessionMessages());
        agent.VerifyAvailable();
    }
}
