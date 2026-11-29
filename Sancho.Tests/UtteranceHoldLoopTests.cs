using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The wake loop driven through its test seams (constant clock, replaceable
/// delay): a due batch sends on a deadline wake, an idle signal is never lost,
/// an overdue deadline sends without sleeping for a negative duration, and a
/// close ends the loop from either wait.
/// </summary>
public class UtteranceHoldLoopTests
{
    [Fact]
    public async Task DueBatchSendsAfterADeadlineWake()
    {
        var (orchestrator, agent) = Create();
        var clock = 0L;
        orchestrator.Clock = () => clock;
        orchestrator.SubmitUtterance("hi", fromMic: true);
        orchestrator.InputQueue.MarkReady();

        var delayCalled = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        orchestrator.HoldDelay = (milliseconds, _) =>
        {
            delayCalled.TrySetResult(milliseconds);
            return releaseDelay.Task;
        };

        using var cts = new CancellationTokenSource();
        var loop = orchestrator.RunHoldLoopAsync(cts.Token);
        try
        {
            var waited = await delayCalled.Task.WaitAsync(
                TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(UtteranceHold.SilenceMilliseconds, waited);

            clock = UtteranceHold.SilenceMilliseconds;
            releaseDelay.TrySetResult();
            await WaitUntilAsync(() => agent.Sent.Count == 1);
            Assert.Equal("hi", agent.Sent[0]);
        }
        finally
        {
            cts.Cancel();
            await loop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task SignalDuringAnIdleWaitIsNotLost()
    {
        var (orchestrator, agent) = Create();
        var clock = 0L;
        orchestrator.Clock = () => clock;

        var delayCalled = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        orchestrator.HoldDelay = (milliseconds, _) =>
        {
            delayCalled.TrySetResult(milliseconds);
            return releaseDelay.Task;
        };

        using var cts = new CancellationTokenSource();
        var loop = orchestrator.RunHoldLoopAsync(cts.Token);
        try
        {
            await WaitUntilAsync(() => orchestrator.HoldLoopWaitCount > 0);

            // The loop is awaiting the change signal; this accept must be
            // delivered (not drained) so it moves on to the deadline wait.
            orchestrator.SubmitUtterance("hi", fromMic: true);
            var waited = await delayCalled.Task.WaitAsync(
                TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Equal(UtteranceHold.SilenceMilliseconds, waited);

            clock = UtteranceHold.SilenceMilliseconds;
            orchestrator.InputQueue.MarkReady();
            releaseDelay.TrySetResult();
            await WaitUntilAsync(() => agent.Sent.Count == 1);
        }
        finally
        {
            cts.Cancel();
            await loop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task OverdueDeadlineSendsWithoutCallingTheDelay()
    {
        var (orchestrator, agent) = Create();
        var clock = 0L;
        orchestrator.Clock = () => clock;
        orchestrator.SubmitUtterance("hi", fromMic: true);
        clock = 5_000;
        orchestrator.InputQueue.MarkReady();
        orchestrator.HoldDelay = (_, _) =>
            throw new Xunit.Sdk.XunitException("an overdue batch must send immediately");

        using var cts = new CancellationTokenSource();
        var loop = orchestrator.RunHoldLoopAsync(cts.Token);
        try
        {
            await WaitUntilAsync(() => agent.Sent.Count == 1);
            Assert.Equal("hi", agent.Sent[0]);
        }
        finally
        {
            cts.Cancel();
            await loop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task CloseStopsTheLoop()
    {
        var (orchestrator, _) = Create();
        orchestrator.Clock = () => 0;

        using var cts = new CancellationTokenSource();
        var loop = orchestrator.RunHoldLoopAsync(cts.Token);
        await WaitUntilAsync(() => orchestrator.HoldLoopWaitCount > 0);

        orchestrator.CloseHold();

        await loop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(loop.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task CloseWhileADelayIsInFlightStopsTheLoop()
    {
        var (orchestrator, agent) = Create();
        var clock = 0L;
        orchestrator.Clock = () => clock;
        orchestrator.SubmitUtterance("hi", fromMic: true);
        orchestrator.InputQueue.MarkReady();

        var delayCalled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        orchestrator.HoldDelay = (_, _) =>
        {
            delayCalled.TrySetResult();
            return releaseDelay.Task;
        };

        using var cts = new CancellationTokenSource();
        var loop = orchestrator.RunHoldLoopAsync(cts.Token);
        await delayCalled.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        orchestrator.CloseHold();
        releaseDelay.TrySetResult();

        await loop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(loop.IsCompletedSuccessfully);
        Assert.Empty(agent.Sent);
    }

    // ── Helpers ────────────────────────────────────────────────────

    private static (Orchestrator Orchestrator, StubAgent Agent) Create()
    {
        var agent = new StubAgent();
        var display = new Display(TextWriter.Null, () => (120, 40), interactive: true);
        var orchestrator = new Orchestrator(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse([]),
            agentService: agent,
            display: display,
            micMonitor: new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance);
        return (orchestrator, agent);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new Xunit.Sdk.XunitException("Condition was not met within 5 seconds.");
            await Task.Delay(10);
        }
    }
}
