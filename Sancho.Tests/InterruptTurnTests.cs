using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Sancho.Console.Transcription;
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
    private static readonly ConsoleKeyInfo CtrlC =
        new('\u0003', ConsoleKey.C, shift: false, alt: false, control: true);
    private static readonly ConsoleKeyInfo MuteKey =
        new('\0', ConsoleKey.F2, shift: false, alt: false, control: false);

    private const string IdleLine = "⏹ Nothing to interrupt — press Ctrl+C again to quit";
    private const string InterruptedLine = "⏹ Interrupted";

    [Fact]
    public async Task SingleInterruptWritesOneLineAndKeepsTheStreamAlive()
    {
        var clock = 0L;
        await using var session = new Session(() => clock);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        await WaitUntilAsync(() => session.Text.Contains("🤖"));

        clock = 100;
        Assert.True(session.Orchestrator.HandleKey(CtrlC));

        Assert.Equal(1, Count(session.Text, InterruptedLine));
        Assert.DoesNotContain("Assistant stopped", session.Text);
        Assert.False(session.ConsumeCompleted);
        Assert.False(session.LifetimeCancelled);

        // The stream still accepts the next turn.
        session.Orchestrator.InputQueue.EnqueueUtterances([new QueuedSpeech("next", true, 1)]);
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
        Assert.True(session.Orchestrator.HandleKey(CtrlC));

        // A different turn starts; its interrupt is a fresh first press. Speech
        // queued for that turn must survive both interruptions.
        session.Agent!.StartTurn("second");
        session.Orchestrator.InputQueue.EnqueueUtterances(
            [new QueuedSpeech("queued during the interrupt", true, 1)]);
        clock = 500;
        Assert.True(session.Orchestrator.HandleKey(CtrlC));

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
        // Wait for the consumer to see the turn start (which clears the arm)
        // before pressing: otherwise the press can race that handler.
        await WaitUntilAsync(() => session.Text.Contains("🤖"));
        clock = 100;
        Assert.True(session.Orchestrator.HandleKey(CtrlC));

        clock = 1_100; // +1000 ms, same unresolved turn
        Assert.False(session.Orchestrator.HandleKey(CtrlC));
    }

    [Fact]
    public async Task PressAfterTheTurnResolvesStartsAFreshArm()
    {
        var clock = 0L;
        await using var session = new Session(() => clock);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        clock = 0;
        Assert.True(session.Orchestrator.HandleKey(CtrlC)); // interrupt A, clears the arm

        clock = 100;
        Assert.True(session.Orchestrator.HandleKey(CtrlC)); // idle press arms the quit
        Assert.Contains(IdleLine, session.Text);

        clock = 500;
        Assert.False(session.Orchestrator.HandleKey(CtrlC)); // within the fresh idle window
    }

    [Fact]
    public async Task SpeechDuringAndAfterTheInterruptFlowsAsTheNextTurn()
    {
        var clock = 0L;
        await using var session = new Session(() => clock, completeInterruptInline: false);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        session.Orchestrator.InputQueue.EnqueueUtterances([new QueuedSpeech("during", true, 1)]);

        clock = 100;
        Assert.True(session.Orchestrator.HandleKey(CtrlC));

        session.Orchestrator.InputQueue.EnqueueUtterances([new QueuedSpeech("after", true, 2)]);
        session.Agent!.Emit(AgentEvent.Ready.Instance);

        await WaitUntilAsync(() => session.Agent!.Sent.Count == 2);
        session.Agent!.Emit(AgentEvent.Ready.Instance);
        await WaitUntilAsync(() => session.Agent!.Sent.Count == 3);
        Assert.Equal("first", session.Agent!.Sent[0]);
        Assert.Equal("during", session.Agent!.Sent[1]);
        Assert.Equal("after", session.Agent!.Sent[2]);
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
        Assert.True(session.Orchestrator.HandleKey(CtrlC));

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
    public async Task ErrorAfterThePressIsAlwaysShown()
    {
        var clock = 0L;
        await using var session = new Session(() => clock, completeInterruptInline: false);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        clock = 100;
        Assert.True(session.Orchestrator.HandleKey(CtrlC));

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

        Assert.True(session.Orchestrator.HandleKey(CtrlC));

        Assert.Equal(1, Count(session.Text, IdleLine));
        Assert.Empty(session.Agent!.Sent);
        Assert.Empty(session.Orchestrator.InputQueue.Snapshot());

        session.Orchestrator.InputQueue.EnqueueUtterances([new QueuedSpeech("hello", true, 1)]);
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

        Assert.True(session.Orchestrator.HandleKey(CtrlC));
        Assert.Equal(1, Count(session.Text, IdleLine));

        clock = Orchestrator.QuitWindowMilliseconds + 1;
        Assert.True(session.Orchestrator.HandleKey(CtrlC));

        // Exactly one hint per re-arm, not merely two across both presses.
        Assert.Equal(2, Count(session.Text, IdleLine));
    }

    [Fact]
    public async Task NotesModeInterruptNeverStartsAnAgent()
    {
        var clock = 0L;
        await using var session = new Session(() => clock, withAgent: false, args: ["--notes"]);

        Assert.True(session.Orchestrator.HandleKey(CtrlC));
        Assert.Contains(IdleLine, session.Text);

        clock = 1_000;
        Assert.False(session.Orchestrator.HandleKey(CtrlC));
        Assert.Null(session.Agent);
    }

    [Fact]
    public async Task MuteAndInterruptKeepSeparateWindows()
    {
        var clock = 0L;
        await using var session = new Session(() => clock);
        await session.WaitForInitialReady();

        Assert.True(session.Orchestrator.HandleKey(MuteKey)); // mute at 0
        clock = 300;
        Assert.True(session.Orchestrator.HandleKey(CtrlC));    // arm inside the 700 ms mute window
        Assert.Contains(IdleLine, session.Text);

        clock = 800; // past the mute repeat window: unmute
        Assert.True(session.Orchestrator.HandleKey(MuteKey));
        Assert.Contains("🎤 Microphone active", session.Text);

        // The mute press did not clear or consume the interrupt window.
        clock = 1_000;
        Assert.False(session.Orchestrator.HandleKey(CtrlC));
    }

    [Fact]
    public async Task InterruptIsLoggedAtInformation()
    {
        var clock = 0L;
        await using var session = new Session(() => clock);
        await session.WaitForInitialReady();

        session.Agent!.StartTurn("first");
        clock = 100;
        Assert.True(session.Orchestrator.HandleKey(CtrlC));

        clock = 1_000;
        Assert.True(session.Orchestrator.HandleKey(CtrlC)); // idle arm
        clock = 2_000;
        Assert.False(session.Orchestrator.HandleKey(CtrlC)); // force quit

        var information = session.Logger.Entries.Where(e => e.Level == LogLevel.Information).Select(e => e.Message).ToArray();
        Assert.Contains(information, m => m.Contains("Interrupted the in-flight assistant turn"));
        Assert.Contains(information, m => m.Contains("Assistant turn interrupted"));
        Assert.Contains(information, m => m.Contains("quit armed"));
        Assert.Contains(information, m => m.Contains("stopping Sancho"));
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
            var orchestrator = new Orchestrator(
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
    public async Task EveryTranscriptionEventSubtypeIsHandledWithoutThrowing()
    {
        // One instance per concrete TranscriptionEvent subtype. The reflection
        // check fails when a subtype is added without a sample; consuming the
        // samples then fails with UnreachableException when one has no arm.
        var samples = new Dictionary<Type, TranscriptionEvent>
        {
            [typeof(TranscriptionEvent.Delta)] = new TranscriptionEvent.Delta("partial"),
            [typeof(TranscriptionEvent.Completed)] = new TranscriptionEvent.Completed("text", true),
            [typeof(TranscriptionEvent.SpeechDetected)] = new TranscriptionEvent.SpeechDetected(true),
            [typeof(TranscriptionEvent.Decoding)] = new TranscriptionEvent.Decoding(true),
            [typeof(TranscriptionEvent.CandidateDropped)] = new TranscriptionEvent.CandidateDropped(true),
            [typeof(TranscriptionEvent.Connected)] = new TranscriptionEvent.Connected(),
            [typeof(TranscriptionEvent.Reconnecting)] = new TranscriptionEvent.Reconnecting("reconnecting"),
            [typeof(TranscriptionEvent.Failed)] = new TranscriptionEvent.Failed("failed"),
        };

        var subtypes = typeof(TranscriptionEvent).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(TranscriptionEvent)) && !t.IsAbstract)
            .Select(t => t.Name)
            .OrderBy(name => name)
            .ToArray();
        Assert.Equal(subtypes, samples.Keys.Select(t => t.Name).OrderBy(name => name).ToArray());

        var previousOut = System.Console.Out;
        System.Console.SetOut(new CapturedWriter());
        try
        {
            var orchestrator = new Orchestrator(
                audioSourceFactory: null!,
                transcriptionService: null!,
                cliArgs: CliArgs.Parse([]),
                agentService: new StubAgent(),
                display: new Display(),
                micMonitor: new AudioLevelMonitor(),
                logger: new ListLogger<Orchestrator>());

            using var capture = new CancellationTokenSource();
            using var lifetime = new CancellationTokenSource();
            await orchestrator.ConsumeTranscriptionEvents(
                AsStream(samples.Values), capture, lifetime.Token);
        }
        finally
        {
            System.Console.SetOut(previousOut);
        }
    }

    // ── Helpers ────────────────────────────────────────────────────

    private static async IAsyncEnumerable<T> AsStream<T>(IEnumerable<T> events)
    {
        foreach (var evt in events)
            yield return evt;
        await Task.CompletedTask;
    }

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
        public bool ConsumeCompleted => _consume.IsCompleted;
        public bool LifetimeCancelled => _lifetime.IsCancellationRequested;

        public Session(Func<long> clock, bool completeInterruptInline = true,
            bool withAgent = true, string[]? args = null)
        {
            Agent = withAgent ? new ControllableAgentService { CompleteInterruptInline = completeInterruptInline } : null;
            Display = new Display();
            Orchestrator = new Orchestrator(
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
