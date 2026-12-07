using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Turn interruption as the user sees it: one Ctrl+C abandons only the
/// in-flight turn and keeps the run and queued speech alive; a second press
/// inside the window quits only while that same turn is unresolved (or an idle
/// quit is armed). Output from the abandoned turn is hidden behind exactly one
/// interruption line.
/// </summary>
[Collection("Console capture")]
public class InterruptTurnTests
{
    private const string IdleLine = "⏹ Nothing to interrupt — press Ctrl+C again to quit";
    private const string InterruptedLine = "⏹ Interrupted";
    private const string StoppingLine = "⏹ Stopping Sancho…";

    [Fact]
    public async Task SingleInterruptWritesOneLineAndKeepsTheStreamAlive()
    {
        var clock = 0L;
        await using var session = new Session(() => clock);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        await WaitUntilAsync(() => session.Text.Contains("🤖"));

        clock = 100;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        Assert.Equal(1, Count(session.Text, InterruptedLine));
        Assert.Equal(1, Count(session.HistoryText, InterruptedLine));
        Assert.DoesNotContain("Assistant stopped", session.Text);
        Assert.False(session.ConsumeCompleted);
        Assert.False(session.LifetimeCancelled);

        // The stream still accepts the next turn.
        session.Orchestrator.InputQueue.Add("next");
        session.Orchestrator.InputQueue.MarkReady();
        session.Orchestrator.TryFlushBuffer();
        Assert.Equal(new[] { "first", "next" }, session.Agent!.Sent);
    }

    [Fact]
    public async Task TwoInterruptsInARowDoNotQuit()
    {
        var clock = 0L;
        await using var session = new Session(() => clock);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        clock = 100;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        // A different turn starts; its interrupt is a fresh first press. Speech
        // queued for that turn must survive both interruptions.
        session.Agent!.StartTurn("second");
        session.Orchestrator.InputQueue.Add("queued during the interrupt");
        clock = 500;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        Assert.Equal(2, Count(session.Text, InterruptedLine));
        Assert.Contains("queued during the interrupt", session.Agent!.Sent);
        Assert.False(session.ConsumeCompleted);
    }

    [Fact]
    public async Task SecondPressWhileTheSameTurnIsUnresolvedQuits()
    {
        var clock = 0L;
        await using var session = new Session(() => clock, completeInterruptInline: false);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        clock = 100;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        clock = 1_100; // +1000 ms, same unresolved turn
        Assert.False(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        Assert.Equal(1, Count(session.HistoryText, StoppingLine));
        Assert.Equal(1, Count(session.Text, StoppingLine));
        AssertNoInterruptInformationLogs(session.Logger);
    }

    [Fact]
    public async Task TurnCompleteAfterThePressStillLeavesExactlyOneMarker()
    {
        var clock = 0L;
        await using var session = new Session(() => clock, completeInterruptInline: false);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        clock = 100;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        // The press renders immediately, before any backend acknowledgement.
        Assert.Equal(1, Count(session.HistoryText, InterruptedLine));

        // A cancellation backend may resolve the abandoned turn as TurnComplete
        // instead of TurnInterrupted.
        session.Agent!.Emit(AgentEvent.TurnComplete.Instance);
        session.Agent!.Emit(new AgentEvent.Status("turn complete observed", AgentStatusKind.Info));
        await WaitUntilAsync(() => session.Text.Contains("turn complete observed"));

        Assert.Equal(1, Count(session.HistoryText, InterruptedLine));
        Assert.Equal(1, Count(session.Text, InterruptedLine));
    }

    [Fact]
    public async Task ShutdownDroppingTheAcknowledgementStillLeavesExactlyOneMarker()
    {
        var clock = 0L;
        var session = new Session(() => clock, completeInterruptInline: false);
        try
        {
            await session.WaitForInitialReady();

            session.Agent!.StartTurn("first");
            clock = 100;
            Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

            // The acknowledgement is never emitted (as when shutdown drops the
            // queued TurnInterrupted); the press's own marker is the only one.
            Assert.Equal(1, Count(session.HistoryText, InterruptedLine));
        }
        finally
        {
            await session.DisposeAsync();
        }

        Assert.Equal(1, Count(session.HistoryText, InterruptedLine));
        Assert.Equal(1, Count(session.Text, InterruptedLine));
    }

    [Fact]
    public async Task PressAfterTheTurnResolvesStartsAFreshArm()
    {
        var clock = 0L;
        await using var session = new Session(() => clock);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        clock = 0;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit())); // interrupt A, clears the arm

        clock = 100;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit())); // idle press arms the quit
        Assert.Contains(IdleLine, session.Text);

        clock = 500;
        Assert.False(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit())); // within the fresh idle window
    }

    [Fact]
    public async Task SpeechDuringAndAfterTheInterruptFlowsAsTheNextTurn()
    {
        var clock = 0L;
        await using var session = new Session(() => clock, completeInterruptInline: false);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        session.Orchestrator.InputQueue.Add("during");

        clock = 100;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        session.Orchestrator.InputQueue.Add("after");
        session.Agent!.Emit(AgentEvent.Ready.Instance);

        await WaitUntilAsync(() => session.Agent!.Sent.Count == 2);
        Assert.Equal("first", session.Agent!.Sent[0]);
        Assert.Equal("during" + Environment.NewLine + "after", session.Agent!.Sent[1]);
        Assert.Equal(1, Count(string.Join('\n', session.Agent!.Sent), "first"));
    }

    [Fact]
    public async Task OutputProducedAfterThePressIsNotShown()
    {
        var clock = 0L;
        await using var session = new Session(() => clock, completeInterruptInline: false);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        clock = 100;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        session.Agent!.Emit(new AgentEvent.AssistantText("late assistant text"));
        session.Agent!.Emit(new AgentEvent.ToolUse("BashTool", "rm -rf"));
        session.Agent!.Emit(new AgentEvent.ToolResult("tool-1", false));
        session.Agent!.Emit(new AgentEvent.Status("late status line", AgentStatusKind.Info));
        session.Agent!.Emit(new AgentEvent.Error("sentinel")); // always shown; marks processing

        await WaitUntilAsync(() => session.Text.Contains("⚠ sentinel"));
        Assert.DoesNotContain("late assistant text", session.Text);
        Assert.DoesNotContain("BashTool", session.Text);
        Assert.DoesNotContain("tool-1", session.Text);
        Assert.DoesNotContain("late status line", session.Text);
    }

    [Fact]
    public async Task PendingToolRunIsDiscardedWhenTheTurnIsInterrupted()
    {
        using var writer = new StringWriter();
        using var display = new Display(writer, () => (80, 24), OutputMode.Interactive, () => true);
        display.Start(WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true));
        var agent = new ToolRunInterruptAgent();
        var orchestrator = OrchestratorTestSeams.Create(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse([]),
            agentService: agent,
            display: display,
            micMonitor: new AudioLevelMonitor(),
            logger: new ListLogger<Orchestrator>());
        orchestrator.Clock = () => 100;

        using var lifetime = new CancellationTokenSource();
        var consume = orchestrator.ConsumeAgentEventsAsync(agent.RunAsync(lifetime.Token), lifetime);

        // The stream resumes only after the consumer has recorded the ToolUse,
        // so the run is genuinely pending when the press begins.
        await agent.ToolUseProcessed;

        Assert.True(orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        // The terminal event closes the suppressed run: it must discard, not flush.
        agent.ReleaseTerminal();
        await consume;

        var history = string.Join('\n', display.History.Snapshot().Select(line => line.Text));
        Assert.Contains(InterruptedLine, history);
        Assert.DoesNotContain("🔧 Tool Call", history);
        Assert.DoesNotContain("🔧 Tool Call", writer.ToString());
    }

    [Fact]
    public async Task ErrorAfterThePressIsAlwaysShown()
    {
        var clock = 0L;
        await using var session = new Session(() => clock, completeInterruptInline: false);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        clock = 100;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        session.Agent!.Emit(new AgentEvent.Error("genuine failure"));
        await WaitUntilAsync(() => session.Text.Contains("⚠ genuine failure"));

        // Error does not clear suppression: late text stays hidden.
        session.Agent!.Emit(new AgentEvent.AssistantText("late assistant text"));
        session.Agent!.Emit(new AgentEvent.Error("sentinel"));
        await WaitUntilAsync(() => session.Text.Contains("⚠ sentinel"));
        Assert.DoesNotContain("late assistant text", session.Text);
    }

    [Fact]
    public async Task IdlePressArmsTheQuitWithOneHintAndStartsNoTurn()
    {
        var clock = 0L;
        await using var session = new Session(() => clock);
        await session.WaitForInitialReady();

        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        Assert.Equal(1, Count(session.Text, IdleLine));
        Assert.Equal(1, Count(session.HistoryText, IdleLine));
        Assert.Empty(session.Agent!.Sent);
        Assert.Empty(session.Orchestrator.InputQueue.Snapshot());

        session.Orchestrator.InputQueue.Add("hello");
        session.Orchestrator.InputQueue.MarkReady();
        session.Orchestrator.TryFlushBuffer();
        Assert.Equal(new[] { "hello" }, session.Agent!.Sent);
    }

    [Fact]
    public async Task IdlePressAfterTheWindowArmsAgain()
    {
        var clock = 0L;
        await using var session = new Session(() => clock);
        await session.WaitForInitialReady();

        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));
        Assert.Equal(1, Count(session.Text, IdleLine));

        clock = Orchestrator.QuitWindowMilliseconds + 1;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        // Exactly one hint per re-arm, not merely two across both presses.
        Assert.Equal(2, Count(session.Text, IdleLine));
    }

    [Fact]
    public async Task NotesModeInterruptNeverStartsAnAgent()
    {
        var clock = 0L;
        await using var session = new Session(() => clock, withAgent: false, args: ["--notes"]);

        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));
        Assert.Contains(IdleLine, session.Text);

        clock = 1_000;
        Assert.False(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));
        Assert.Null(session.Agent);
        Assert.Equal(1, Count(session.HistoryText, StoppingLine));
    }

    [Fact]
    public async Task MuteDoesNotConsumeTheInterruptWindow()
    {
        var clock = 0L;
        await using var session = new Session(() => clock);
        await session.WaitForInitialReady();

        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.ToggleMicMute())); // mute at 0
        clock = 300;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit())); // idle press arms the quit
        Assert.Contains(IdleLine, session.Text);

        clock = 800;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.ToggleMicMute())); // unmute
        Assert.Contains("🎤 Microphone active", session.Text);

        // The mute press did not clear or consume the interrupt window: this
        // second interrupt is still inside the armed 2 s window.
        clock = 1_000;
        Assert.False(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));
    }

    [Fact]
    public async Task CtrlCFeedbackLandsInHistoryAndLogsNothingAtInformation()
    {
        var clock = 0L;
        await using var session = new Session(() => clock);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        clock = 100;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        clock = 1_000;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit())); // idle arm
        clock = 2_000;
        Assert.False(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit())); // force quit

        Assert.Equal(1, Count(session.HistoryText, InterruptedLine));
        Assert.Equal(1, Count(session.HistoryText, IdleLine));
        Assert.Equal(1, Count(session.HistoryText, StoppingLine));

        // The workspace owns the alternate screen: a logger Information line
        // would print outside the layout, so these paths stay silent there.
        AssertNoInterruptInformationLogs(session.Logger);
    }

    [Fact]
    public void CtrlCFeedbackRendersInsideTheInteractiveWorkspace()
    {
        var clock = 0L;
        using var writer = new StringWriter();
        using var display = new Display(writer, () => (80, 24), OutputMode.Interactive, () => true);
        display.Start(WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true));
        var logger = new ListLogger<Orchestrator>();
        var orchestrator = OrchestratorTestSeams.Create(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse([]),
            agentService: null,
            display: display,
            micMonitor: new AudioLevelMonitor(),
            logger: logger);
        orchestrator.Clock = () => clock;

        Assert.True(orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));
        Assert.Contains(display.LastFrame, row => row.Contains("Nothing to interrupt"));

        clock = 500; // inside the quit window armed by the idle press
        Assert.False(orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));
        Assert.Contains(display.LastFrame, row => row.Contains("Stopping Sancho"));

        AssertNoInterruptInformationLogs(logger);
    }

    [Fact]
    public async Task EveryAgentEventSubtypeIsHandledWithoutThrowing()
    {
        // One instance per concrete AgentEvent subtype. The reflection check below
        // fails when a subtype is added without a sample; consuming the samples
        // then fails with UnreachableException when a sample has no handling arm.
        var samples = new Dictionary<Type, AgentEvent>
        {
            [typeof(AgentEvent.Ready)] = AgentEvent.Ready.Instance,
            [typeof(AgentEvent.TurnStart)] = AgentEvent.TurnStart.Instance,
            [typeof(AgentEvent.AssistantText)] = new AgentEvent.AssistantText("text"),
            [typeof(AgentEvent.ToolUse)] = new AgentEvent.ToolUse("tool", "input"),
            [typeof(AgentEvent.ToolResult)] = new AgentEvent.ToolResult("id", false),
            [typeof(AgentEvent.TurnComplete)] = AgentEvent.TurnComplete.Instance,
            [typeof(AgentEvent.TurnInterrupted)] = AgentEvent.TurnInterrupted.Instance,
            [typeof(AgentEvent.Status)] = new AgentEvent.Status("status", AgentStatusKind.Info),
            [typeof(AgentEvent.Error)] = new AgentEvent.Error("error"),
        };

        var subtypes = typeof(AgentEvent).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(AgentEvent)) && !t.IsAbstract)
            .Select(t => t.Name)
            .OrderBy(name => name)
            .ToArray();
        Assert.Equal(subtypes, samples.Keys.Select(t => t.Name).OrderBy(name => name).ToArray());

        var previousOut = System.Console.Out;
        System.Console.SetOut(new CapturedWriter());
        try
        {
            var orchestrator = OrchestratorTestSeams.Create(
                audioSourceFactory: null!,
                transcriptionService: null!,
                cliArgs: CliArgs.Parse([]),
                agentService: new ControllableAgentService(),
                display: new Display(),
                micMonitor: new AudioLevelMonitor(),
                logger: new ListLogger<Orchestrator>());

            using var lifetime = new CancellationTokenSource();
            await orchestrator.ConsumeAgentEventsAsync(AsStream(samples.Values), lifetime);
        }
        finally
        {
            System.Console.SetOut(previousOut);
        }
    }

    [Fact]
    public void EveryInputCommandSubtypeIsHandledWithoutThrowing()
    {
        // One sample per concrete InputCommand subtype. The reflection check
        // fails when a subtype is added without a sample; driving the samples
        // then fails with UnreachableException when a sample has no arm.
        var samples = new Dictionary<Type, InputCommand>
        {
            [typeof(InputCommand.ToggleMicMute)] = new InputCommand.ToggleMicMute(),
            [typeof(InputCommand.ToggleOthersMute)] = new InputCommand.ToggleOthersMute(),
            [typeof(InputCommand.InterruptOrQuit)] = new InputCommand.InterruptOrQuit(),
            [typeof(InputCommand.Scroll)] = new InputCommand.Scroll(
                ScrollTarget.Chat, ScrollUnit.Line, ScrollDirection.Older),
            [typeof(InputCommand.InsertCharacter)] = new InputCommand.InsertCharacter('x'),
            [typeof(InputCommand.RemoveLastCharacter)] = new InputCommand.RemoveLastCharacter(),
            [typeof(InputCommand.CommitDraft)] = new InputCommand.CommitDraft(),
            [typeof(InputCommand.ClearDraft)] = new InputCommand.ClearDraft(),
            [typeof(InputCommand.OpenAgentCreationDialog)] = new InputCommand.OpenAgentCreationDialog(),
            [typeof(InputCommand.OpenSessionRenameDialog)] = new InputCommand.OpenSessionRenameDialog(),
            [typeof(InputCommand.SelectNextAgent)] = new InputCommand.SelectNextAgent(),
            [typeof(InputCommand.RemoveSelectedAgent)] = new InputCommand.RemoveSelectedAgent(),
            [typeof(InputCommand.NavigateForward)] = new InputCommand.NavigateForward(),
            [typeof(InputCommand.NavigateBack)] = new InputCommand.NavigateBack(),
            [typeof(InputCommand.Ignore)] = new InputCommand.Ignore(),
        };

        var subtypes = typeof(InputCommand).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(InputCommand)) && !t.IsAbstract)
            .Select(t => t.Name)
            .OrderBy(name => name)
            .ToArray();
        Assert.Equal(subtypes, samples.Keys.Select(t => t.Name).OrderBy(name => name).ToArray());

        var previousOut = System.Console.Out;
        System.Console.SetOut(new CapturedWriter());
        try
        {
            var orchestrator = OrchestratorTestSeams.Create(
                audioSourceFactory: null!,
                transcriptionService: null!,
                cliArgs: CliArgs.Parse([]),
                // A non-null agent keeps this out of notes mode, so an
                // accidentally non-empty commit cannot hit a null notes writer.
                agentService: new ControllableAgentService(),
                display: new Display(),
                micMonitor: new AudioLevelMonitor(),
                logger: new ListLogger<Orchestrator>());

            foreach (var sample in samples.Values)
                Assert.True(orchestrator.HandleCommand(sample));
        }
        finally
        {
            System.Console.SetOut(previousOut);
        }
    }

    [Fact]
    public void InterruptTargetsOnlyTheSelectedWorkspace()
    {
        var display = MultiDisplay("one", "two");
        var one = new RecordingAgent { InterruptResult = true };
        var two = new RecordingAgent { InterruptResult = true };
        var orchestrator = CreateMulti(display, ("one", one), ("two", two));
        display.SelectAgent("two");
        orchestrator.Clock = () => 100;

        Assert.True(orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        Assert.Equal(0, one.InterruptCount);
        Assert.Equal(1, two.InterruptCount);
        Assert.False(orchestrator.Workspaces[0].TurnState.IsSuppressed);
        Assert.True(orchestrator.Workspaces[1].TurnState.IsSuppressed);
    }

    [Fact]
    public void SuppressionIsSetBeforeInterrupt()
    {
        var display = MultiDisplay("one");
        var agent = new RecordingAgent { InterruptResult = true };
        var workspace = OrchestratorTestSeams.CreateWorkspace(
            CliArgs.Parse([]), agent, display, new AudioLevelMonitor(), null,
            new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance),
            id: "one", number: 1, displayName: "one");
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [workspace], display, new AudioLevelMonitor(),
            NullLogger<Orchestrator>.Instance);

        var observed = false;
        agent.OnInterrupt = () => observed = workspace.TurnState.IsSuppressed;
        orchestrator.Clock = () => 100;

        Assert.True(orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));
        Assert.True(observed, "the press must suppress before calling Interrupt().");
    }

    [Fact]
    public void HandleCancelKeyPressFirstSecondThirdPress()
    {
        var display = MultiDisplay("one");
        var workspace = OrchestratorTestSeams.CreateWorkspace(
            CliArgs.Parse([]), agentService: null, display, new AudioLevelMonitor(), null,
            new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance),
            id: "one", number: 1, displayName: "one");
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [workspace], display, new AudioLevelMonitor(),
            NullLogger<Orchestrator>.Instance);
        var clock = 0L;
        orchestrator.Clock = () => clock;

        // Every first/second press is suppressed (returns false); only the
        // further press after shutdown is requested escapes.
        Assert.False(orchestrator.HandleCancelKeyPress());
        Assert.Contains("Nothing to interrupt", OrchestratorTestSeams.History(display));

        clock = 500;
        Assert.False(orchestrator.HandleCancelKeyPress());
        Assert.Contains("Stopping Sancho", OrchestratorTestSeams.History(display));

        Assert.True(orchestrator.HandleCancelKeyPress());
    }

    [Fact]
    public async Task AnotherAgentsTurnBoundaryDoesNotDisarmTheQuit()
    {
        var display = MultiDisplay("one", "two");
        var one = new RecordingAgent { InterruptResult = true };
        var workspaces = new List<AgentWorkspace>
        {
            OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse([]), one, display, new AudioLevelMonitor(), null,
                new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance),
                id: "one", number: 1, displayName: "one"),
            OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse([]), new ImmediateReadyAgent(), display, new AudioLevelMonitor(), null,
                new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance),
                id: "two", number: 2, displayName: "two"),
        };
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), workspaces, display, new AudioLevelMonitor(),
            NullLogger<Orchestrator>.Instance);
        display.SelectAgent("one");
        var clock = 100L;
        orchestrator.Clock = () => clock;

        // Arm the quit by interrupting one while two is still running.
        Assert.True(orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        // Two reaches its own Ready/terminal boundary. That must not clear the
        // arm recorded for one.
        using var lifetime = new CancellationTokenSource();
        await workspaces[1].ConsumeAgentEventsAsync(
            ((ImmediateReadyAgent)workspaces[1].Agent!).RunAsync(lifetime.Token), lifetime);

        clock = 500;
        Assert.False(orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));
    }

    // ── Helpers ────────────────────────────────────────────────────

    private static Display MultiDisplay(params string[] ids)
    {
        var descriptors = ids
            .Select((id, index) => new AgentDescriptor(id, index + 1, id))
            .ToArray();
        return new Display(descriptors, new StringWriter(), () => (80, 24), OutputMode.Plain, () => false);
    }

    private static Orchestrator CreateMulti(
        Display display, params (string Id, AgentService Agent)[] agents)
    {
        var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
        var workspaces = agents
            .Select((pair, index) => OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse([]), pair.Agent, display, new AudioLevelMonitor(), null, factory,
                id: pair.Id, number: index + 1, displayName: pair.Id))
            .ToArray();
        return OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), workspaces, display, new AudioLevelMonitor(),
            NullLogger<Orchestrator>.Instance);
    }

    private sealed class ImmediateReadyAgent : AgentService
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

    private static async IAsyncEnumerable<AgentEvent> AsStream(IEnumerable<AgentEvent> events)
    {
        foreach (var evt in events)
            yield return evt;
        await Task.CompletedTask;
    }

    // The four interrupt-path messages must never reach Information while the
    // workspace owns the alternate screen; Debug is fine.
    private static readonly string[] InterruptLogMessages =
    [
        "Interrupted the in-flight assistant turn",
        "Assistant turn interrupted",
        "quit armed",
        "stopping Sancho",
    ];

    private static void AssertNoInterruptInformationLogs(ListLogger<Orchestrator> logger)
        => Assert.DoesNotContain(logger.Entries, entry =>
            entry.Level == LogLevel.Information &&
            InterruptLogMessages.Any(message => entry.Message.Contains(message, StringComparison.Ordinal)));

    private static int Count(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }
        return count;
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

    /// <summary>Drives one orchestrator with a controllable agent and captured stdout.</summary>
    private sealed class Session : IAsyncDisposable
    {
        private readonly CancellationTokenSource _lifetime = new();
        private readonly Task _consume;
        private readonly TextWriter _previousOut;
        private readonly CapturedWriter _captured = new();

        public Orchestrator Orchestrator { get; }
        public ControllableAgentService? Agent { get; }
        public Display Display { get; }
        public ListLogger<Orchestrator> Logger { get; } = new();
        public string Text => _captured.Text;
        public string HistoryText => string.Join('\n', Display.History.Snapshot().Select(line => line.Text));
        public bool ConsumeCompleted => _consume.IsCompleted;
        public bool LifetimeCancelled => _lifetime.IsCancellationRequested;

        public Session(Func<long> clock, bool completeInterruptInline = true,
            bool withAgent = true, string[]? args = null)
        {
            Agent = withAgent ? new ControllableAgentService { CompleteInterruptInline = completeInterruptInline } : null;
            Display = new Display();
            Orchestrator = OrchestratorTestSeams.Create(
                audioSourceFactory: null!,
                transcriptionService: null!,
                cliArgs: CliArgs.Parse(args ?? []),
                agentService: Agent,
                display: Display,
                micMonitor: new AudioLevelMonitor(),
                logger: Logger);
            Orchestrator.Clock = clock;

            _previousOut = System.Console.Out;
            System.Console.SetOut(_captured);
            _consume = Agent is null
                ? Task.CompletedTask
                : Orchestrator.ConsumeAgentEventsAsync(Agent.RunAsync(_lifetime.Token), _lifetime);
        }

        public Task WaitForInitialReady() => Agent?.InitialReady ?? Task.CompletedTask;

        public async ValueTask DisposeAsync()
        {
            _lifetime.Cancel();
            try { await _consume; }
            catch (OperationCanceledException) { }
            _lifetime.Dispose();
            System.Console.SetOut(_previousOut);
        }
    }

    private sealed class CapturedWriter : TextWriter
    {
        private readonly StringBuilder _text = new();
        private readonly object _gate = new();

        public override Encoding Encoding => Encoding.UTF8;
        public override void Write(char value) { lock (_gate) _text.Append(value); }
        public override void Write(string? value) { lock (_gate) _text.Append(value); }
        public override void WriteLine(string? value) { lock (_gate) _text.AppendLine(value); }
        public string Text { get { lock (_gate) return _text.ToString(); } }
    }

    /// <summary>
    /// Test backend that yields a tool run and then waits for the test to release
    /// the turn's terminal events, so a pending run is deterministic before the
    /// press. It signals once the consumer has processed the ToolUse.
    /// </summary>
    private sealed class ToolRunInterruptAgent : AgentService
    {
        private readonly TaskCompletionSource _toolUseProcessed =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource _release =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ToolUseProcessed => _toolUseProcessed.Task;

        public void ReleaseTerminal() => _release.TrySetResult();

        public override async IAsyncEnumerable<AgentEvent> RunAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return AgentEvent.TurnStart.Instance;
            yield return new AgentEvent.ToolUse("Bash", "rm -rf");
            _toolUseProcessed.TrySetResult();
            await _release.Task.WaitAsync(ct);
            yield return AgentEvent.TurnInterrupted.Instance;
            yield return AgentEvent.Ready.Instance;
        }

        public override bool ContinueSession => false;
        public override void Send(string sentence) { }
        public override bool Interrupt() => true;
        public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) => [];
        public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages() => [];
        public override void VerifyAvailable() { }
    }

    /// <summary>
    /// Test backend whose turns stay open until the test ends them. An inline
    /// interrupt publishes the terminal events and waits until the consumer has
    /// processed them, so a stale arm applied after Interrupt() is observable.
    /// </summary>
    private sealed class ControllableAgentService : AgentService
    {
        private readonly Channel<AgentEvent> _events = Channel.CreateUnbounded<AgentEvent>();
        private TaskCompletionSource _readyObserved = NewSignal();
        private readonly TaskCompletionSource _initialReady = NewSignal();
        private volatile bool _liveTurn;

        public List<string> Sent { get; } = [];
        public bool CompleteInterruptInline { get; set; } = true;
        public Task InitialReady => _initialReady.Task;

        private static TaskCompletionSource NewSignal() =>
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override bool ContinueSession => false;
        public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) => [];
        public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages() => [];
        public override void VerifyAvailable() { }

        public override void Send(string sentence)
        {
            Sent.Add(sentence);
            BeginTurn();
        }

        public void StartTurn(string request)
        {
            Sent.Add(request);
            BeginTurn();
        }

        public void BeginTurn()
        {
            _liveTurn = true;
            _events.Writer.TryWrite(AgentEvent.TurnStart.Instance);
        }

        public void Emit(AgentEvent evt) => _events.Writer.TryWrite(evt);

        public override bool Interrupt()
        {
            if (!_liveTurn)
                return false;
            _liveTurn = false;

            if (CompleteInterruptInline)
            {
                _readyObserved = NewSignal();
                _events.Writer.TryWrite(AgentEvent.TurnInterrupted.Instance);
                _events.Writer.TryWrite(AgentEvent.Ready.Instance);
                _readyObserved.Task.Wait(TimeSpan.FromSeconds(5));
            }
            return true;
        }

        public override async IAsyncEnumerable<AgentEvent> RunAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return AgentEvent.Ready.Instance;
            _initialReady.TrySetResult();
            await foreach (var evt in _events.Reader.ReadAllAsync(ct))
            {
                yield return evt;
                if (evt is AgentEvent.Ready)
                    _readyObserved.TrySetResult();
            }
        }
    }
}

internal sealed class ListLogger<T> : ILogger<T>
{
    public List<(LogLevel Level, string Message)> Entries { get; } = [];

    public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
    public bool IsEnabled(LogLevel logLevel) => true;

    public void Log<TState>(LogLevel logLevel, EventId eventId, TState state,
        Exception? exception, Func<TState, Exception?, string> formatter)
        => Entries.Add((logLevel, formatter(state, exception)));
}
