using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// P1 failure isolation: one backend's stream ending marks only that row/queue/
/// input unavailable; the process and every other agent keep running. Stream
/// teardown (fan-out unsubscribe, buffer abort) is P2.
/// </summary>
public class AgentFailureIsolationTests
{
    [Fact]
    public async Task EndedBackendStopsItsRowQueueAndInputWhileTheOtherKeepsRunning()
    {
        using var writer = new StringWriter();
        var descriptors = new[]
        {
            new AgentDescriptor("fail", 1, "fail"),
            new AgentDescriptor("ok", 2, "ok"),
        };
        var display = new Display(
            descriptors, writer, () => (80, 24), OutputMode.Interactive, () => true, showRoster: true);
        var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
        var failing = OrchestratorTestSeams.CreateWorkspace(
            CliArgs.Parse([]), new EndingAgent(), display, new AudioLevelMonitor(), null, factory,
            id: "fail", number: 1, displayName: "fail");
        var healthy = OrchestratorTestSeams.CreateWorkspace(
            CliArgs.Parse([]), new RecordingAgent(), display, new AudioLevelMonitor(), null, factory,
            id: "ok", number: 2, displayName: "ok");
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [failing, healthy], display, new AudioLevelMonitor(),
            NullLogger<Orchestrator>.Instance);
        display.Start(["Sancho"]);

        using var lifetime = new CancellationTokenSource();
        await failing.ConsumeAgentEventsAsync(((EndingAgent)failing.Agent!).RunAsync(lifetime.Token), lifetime);

        Assert.True(failing.IsFailed);
        Assert.False(healthy.IsFailed);
        Assert.False(failing.InputQueue.Add("refused"));
        Assert.True(healthy.InputQueue.Add("accepted"));

        display.SelectAgent("fail");
        Assert.False(display.InputRow.Available);
        display.SelectAgent("ok");
        Assert.True(display.InputRow.Available);

        // Failure remains available in workspace state, while roster rows show audio state only.
        Assert.Contains(display.LastFrame, row => row.Contains("fail 🎤"));
        Assert.Contains(display.LastFrame, row => row.Contains("ok 🎤"));

        // Another agent still completes a turn through its own backend.
        var okAgent = (RecordingAgent)healthy.Agent!;
        healthy.InputQueue.MarkReady();
        healthy.TryFlushBuffer();
        Assert.Equal(new[] { "accepted" }, okAgent.Sent);
    }

    private sealed class EndingAgent : AgentService
    {
        public override bool ContinueSession => false;
        public override bool Interrupt() => false;
        public override void Send(string sentence) { }
        public override void VerifyAvailable() { }
        public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) => [];
        public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages() => [];

        public override async IAsyncEnumerable<AgentEvent> RunAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return AgentEvent.Ready.Instance;
            await Task.CompletedTask;
        }
    }
}
