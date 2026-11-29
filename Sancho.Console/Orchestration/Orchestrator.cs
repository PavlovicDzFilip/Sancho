using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Transcription;

namespace Sancho.Console.Orchestration;

public sealed class Orchestrator(
    AudioSourceFactory audioSourceFactory,
    LocalTranscriptionService transcriptionService,
    CliArgs cliArgs,
    AgentService? agentService,
    Display display,
    AudioLevelMonitor micMonitor,
    ILogger<Orchestrator> logger)
{
    // Most recent ~30 s of audio is kept in the channel: a disconnect outage
    // buffers recent speech for replay without growing memory forever.
    private const int BufferedAudioSeconds = 30;
    private const int AudioChunkMilliseconds = 100; // matches the capture sources' chunk size

    // F2 is the mute toggle. Auto-repeat from a held key arrives faster than a
    // deliberate second press, so repeats inside this window are ignored. The
    // window sits above the usual OS repeat delay (~500 ms).
    private const ConsoleKey MuteKey = ConsoleKey.F2;
    internal const long MuteRepeatWindowMilliseconds = 700;

    /// <summary>
    /// True when <c>--notes</c> was passed: transcriptions append to a notes
    /// file in the current directory and the agent (null in this mode) is
    /// never involved.
    /// </summary>
    private bool NotesMode => agentService is null;

    /// <summary>True when <c>--meeting</c> was passed: mic + system output.</summary>
    private bool MeetingMode => cliArgs.Meeting;

    private StreamWriter? _notes;

    private readonly AgentInputQueue _inputQueue = new();
    private readonly UtteranceHold _hold = new();

    // Serializes the hold→queue handoff (peek/enqueue/commit) with the pending
    // view, so a released batch can never be enqueued twice or reordered
    // against a concurrent accept. Lock order is always this gate first.
    private readonly object _pendingGate = new();
    private long _nextPendingSequence;

    // The wake loop's change signal. DropWrite coalesces bursts: the loop
    // recomputes the deadline after every wake, so a dropped signal is safe.
    private readonly Channel<bool> _holdChanged = Channel.CreateBounded<bool>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropWrite,
        SingleReader = true,
        SingleWriter = false,
    });

    private readonly AudioLevelMonitor _othersMonitor = new();
    private string? _currentDelta;

    // One process-wide mute owned by this run. It gates microphone audio at the
    // capture call site and drives the key toggle and status rendering.
    private readonly MicrophoneMute _mute = new();

    // Test seam for the auto-repeat window; the real key reader uses the clock.
    internal Func<long> Clock { get; set; } = () => Environment.TickCount64;
    private long? _lastMuteKeyTicks;

    // Seam for the hold wake loop: production waits on Task.Delay, tests
    // complete the returned task without sleeping.
    internal Func<long, CancellationToken, Task> HoldDelay { get; set; } =
        (milliseconds, ct) => Task.Delay(TimeSpan.FromMilliseconds(milliseconds), ct);

    // Test seam (like Clock/ReadKey): counts waits on the hold signal.
    internal int HoldLoopWaitCount;

    // The key reader used by the key loop. Tests replace it to simulate a
    // redirected stdin, where Console.ReadKey throws.
    internal Func<ConsoleKeyInfo> ReadKey { get; set; } =
        () => System.Console.ReadKey(intercept: true);

    // F3 interrupt: one Ctrl+C abandons the in-flight turn; a second press
    // within the quit window quits only while that same turn is still
    // unresolved (or an idle quit is armed). Every turn lifecycle event clears
    // the arm, so interrupting two different turns is two first presses.
    internal const long QuitWindowMilliseconds = 2000;
    private long _escalationAt = -1; // -1 = unarmed; read/written with Interlocked
    // Output produced between the press and the terminal event belongs to the
    // abandoned turn and must not paint over the history.
    private volatile bool _suppressTurnOutput;

    // The status bar shows the transcription state plus a live mic suffix;
    // the monitor loop re-renders it so signal loss appears without an event.
    private string _statusBase = "";
    private Display.HistoryColor _statusColor = Display.HistoryColor.Warn;
    private bool _clipWarned;

    // The idle cue rendered where the next transcribed sentence will appear:
    // it prompts the user to speak, then reassures them while audio is being
    // captured before the pause.
    private string? _hintText;
    private Display.HistoryColor _hintColor = Display.HistoryColor.Dim;

    // Stream-aware cue wording. In single-stream modes these are exactly the
    // strings the UI has always shown; in meeting mode they name the stream
    // that is active and never tell the user to talk for the system output.
    // While the mic is muted only mic-originated cues are replaced, so the
    // Others stream still names itself.
    private string IdleHint => _mute.IsMuted
        ? MutedHint
        : MeetingMode
            ? "🎤 Me · 🔊 Others — listening…"
            : "🎤 Start talking…";

    private string MutedHint => MeetingMode
        ? "🔇 Me muted — 🔊 Others still listening (F2 to unmute)"
        : "🔇 Microphone muted — press F2 to unmute";

    private string ListeningHint(bool fromMic)
    {
        if (fromMic && _mute.IsMuted)
            return MutedHint;
        return !MeetingMode
            ? "🎤 Listening — I'll transcribe when you pause"
            : fromMic
                ? "🎤 Me — listening; I'll transcribe when you pause"
                : "🔊 Others — listening; I'll transcribe when they pause";
    }

    private string TranscribingHint(bool fromMic)
    {
        if (fromMic && _mute.IsMuted)
            return MutedHint;
        return !MeetingMode
            ? "⏳ Transcribing…"
            : fromMic
                ? "⏳ Transcribing Me…"
                : "⏳ Transcribing Others…";
    }

    /// <summary>The system-output stream's level tracker (test seam; no rendering side effects).</summary>
    internal AudioLevelMonitor OthersMonitor => _othersMonitor;

    /// <summary>The pending-speech queue (test seam; not production API).</summary>
    internal AgentInputQueue InputQueue => _inputQueue;

    /// <summary>The utterance hold (test seam; not production API).</summary>
    internal UtteranceHold Hold => _hold;

    public async Task RunAsync(CancellationToken ct)
    {
        var keysAvailable = !System.Console.IsInputRedirected;
        var audioSource = audioSourceFactory.Create();
        using var audioSourceOwnership = audioSource as IDisposable;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(
            BufferedAudioSeconds * 1000 / AudioChunkMilliseconds)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleWriter = true,
            SingleReader = true,
        });

        // Separate from cts so a transcription failure can stop the mic
        // independently, but linked to it so shutdown cancels capture too.
        using var captureCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);

        IAudioSource? loopback = null;
        Channel<byte[]>? loopbackChannel = null;
        if (MeetingMode)
        {
            loopback = audioSourceFactory.CreateLoopback();
            loopbackChannel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(
                BufferedAudioSeconds * 1000 / AudioChunkMilliseconds)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleWriter = true,
                SingleReader = true,
            });
        }
        using var loopbackOwnership = loopback as IDisposable;

        // Take the screen only after the interactive microphone/loopback pickers
        // have run on the normal terminal, so their output is never drawn into
        // and left behind inside the alternate-buffer workspace.
        display.Start(WorkspaceFrame.ComposeLegend(NotesMode, keysAvailable));

        // The box is ready with no keystroke; redirected stdin makes it
        // unavailable rather than pretending it can commit.
        display.Input.SetAvailable(keysAvailable);

        if (NotesMode)
        {
            var notesPath = Path.Combine(cliArgs.ResolveWorkingDirectory(),
                $"sancho-notes-{DateTime.Now:yyyy-MM-dd}.md");
            _notes = new StreamWriter(notesPath, append: true, Encoding.UTF8) { AutoFlush = true };
            display.History.AppendLine(
                $"📝 Transcribing to {Path.GetFileName(notesPath)} — the assistant is not involved.");
        }

        // Control hints live only in the legend; the banner is purely informational.
        foreach (var line in BuildStartupBanner(NotesMode, MeetingMode))
            display.History.AppendLine(line);

        if (agentService is { ContinueSession: true })
            PrintContinuedSession();

        // Render the transcript panel immediately so the task area is visible on startup.
        display.Transcript.Clear();
        SetStatus("transcription: connecting…", Display.HistoryColor.Warn);

        SetHint(IdleHint, Display.HistoryColor.Dim);
        UpdateTranscript();

        // The ALSA mixer knows for certain whether the mic-mute switch is on
        // (the physical button toggles the Capture switch) — warn once at
        // startup; the status bar tracks the live signal from here on.
        var mutedCards = AlsaMixerCheck.FindMutedCaptureControls(logger);
        if (mutedCards.Count > 0)
        {
            var cardHint = mutedCards[0].Replace("card ", "-c ");
            display.History.AppendLine(
                $"⚠ Microphone appears muted ({string.Join(", ", mutedCards)}) — unmute with: amixer {cardHint} sset Capture cap",
                Display.HistoryColor.Warn);
        }

        // Resolve both sources and finish setup before starting either capture.
        // Missing loopback support must not leave an already-running microphone.
        // Both adapters are plain capture: the mic writer applies the mute gate
        // and then the level meter at the publish boundary, so the meter sees the
        // gated stream; the loopback writer only meters.
        var captureTask = audioSource.CaptureAsync(
            new MuteGatedWriter(new LevelTrackedWriter(channel.Writer, micMonitor), _mute),
            captureCts.Token);
        var loopbackTask = loopback is null
            ? null
            : loopback.CaptureAsync(
                new LevelTrackedWriter(loopbackChannel!.Writer, _othersMonitor), captureCts.Token);
        var agentEvents = agentService?.RunAsync(cts.Token);
        var agentTask = agentEvents is null ? null : ConsumeAgentEventsAsync(agentEvents, cts);
        var transcribeTask = MeetingMode
            ? RunMeetingTranscriptionLoopAsync(
                channel.Reader.ReadAllAsync(cts.Token),
                loopbackChannel!.Reader.ReadAllAsync(cts.Token),
                captureCts, cts.Token)
            : RunTranscriptionLoopAsync(
                channel.Reader.ReadAllAsync(cts.Token), captureCts, cts.Token);
        var micTask = MonitorMicAsync(cts.Token);
        var holdTask = agentService is null ? null : RunHoldLoopAsync(cts.Token);

        void OnCancelKeyPress(object? sender, System.ConsoleCancelEventArgs e)
        {
            // Unix delivers Ctrl+C as SIGINT rather than a ReadKey keystroke.
            // Once shutdown has begun, let a further SIGINT terminate instead of
            // being swallowed by a handler that only cancels an already-cancelled run.
            if (cts.IsCancellationRequested)
            {
                e.Cancel = false;
                return;
            }
            e.Cancel = true;
            cts.Cancel();
        }

        // While the key loop runs, Ctrl+C is read as a keystroke so one press
        // can interrupt a turn. Capture the previous mode and restore it as soon
        // as we decide to quit, in the key task's finally, and in the outer
        // finally as a backstop. Restore is attempted even if the setter threw.
        Action restoreControlC = () => { };
        if (keysAvailable)
        {
            bool? previous = null;
            try { previous = System.Console.TreatControlCAsInput; }
            catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
            {
            }
            if (previous is { } value)
            {
                try { System.Console.TreatControlCAsInput = true; }
                catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
                {
                    // Fall back to Ctrl+C's SIGINT path.
                }
                restoreControlC = () =>
                {
                    try { System.Console.TreatControlCAsInput = value; }
                    catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException) { }
                };
            }
        }

        System.Console.CancelKeyPress += OnCancelKeyPress;
        try
        {
            // Windows delivers Ctrl+C as a ReadKey keystroke; Unix delivers it
            // as SIGINT (CancelKeyPress). Either path stops the run.
            var keyTask = Task.Run(() => RunKeyLoopAsync(cts, restoreControlC));

            var cancelTask = Task.Delay(Timeout.Infinite, cts.Token);
            await Task.WhenAny(keyTask, cancelTask);

            // A key handler that somehow escaped its containment must be seen
            // here: WhenAny treats a faulted task like a finished one (quit).
            if (keyTask.IsFaulted && keyTask.Exception is { } keyFault)
                logger.LogError(keyFault, "Key loop faulted");

            await cts.CancelAsync();
            var shutdownTasks = new List<Task> { captureTask, transcribeTask, micTask };
            if (holdTask is not null) shutdownTasks.Add(holdTask);
            if (loopbackTask is not null) shutdownTasks.Add(loopbackTask);
            if (agentTask is not null) shutdownTasks.Add(agentTask);
            await Task.WhenAll(shutdownTasks);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        finally
        {
            System.Console.CancelKeyPress -= OnCancelKeyPress;
            restoreControlC();
            _notes?.Dispose();
            // Complete only after the tasks (including the wake loop) are
            // awaited; the loop also catches ChannelClosedException for an
            // abnormal exit that reaches here first.
            _holdChanged.Writer.TryComplete();
        }

        display.Complete();
    }

    private void PrintContinuedSession()
    {
        // Show the full previous session, in order, untruncated.
        var messages = agentService!.GetSessionMessages();
        if (messages.Count == 0)
        {
            display.History.AppendLine("   (no prior session found)", Display.HistoryColor.Dim);
            return;
        }

        display.History.AppendLine("── Continuing session ──", Display.HistoryColor.Dim);
        foreach (var (isUser, text) in messages)
        {
            if (isUser)
                display.History.AppendLine($"💬 {text}");
            else
                display.History.AppendLine($"🤖 {text}", Display.HistoryColor.Claude);
        }
    }

    /// <summary>
    /// The informational startup lines. Control text lives only in the sidebar
    /// legend, so this banner carries no Ctrl+C/F2/Tab hints.
    /// </summary>
    internal static IReadOnlyList<string> BuildStartupBanner(bool notes, bool meeting)
    {
        var lines = new List<string>();
        if (!notes)
        {
            lines.Add("🎤 Live transcription + assistant started.");
            lines.Add("   Flags: --continue / -c   pick a previous session to resume");
        }
        lines.Add("   Speak naturally.");
        if (meeting)
            lines.Add("🎤 Me + 🔊 Others — meeting mode, lines labeled Me/Others.");
        return lines;
    }

    // ── Key handling ──────────────────────────────────────────────

    /// <summary>
    /// Reads and dispatches keys until the run stops. When stdin is redirected
    /// the reader throws <see cref="InvalidOperationException"/> and the loop
    /// waits on cancellation: only SIGINT can end the run.
    /// </summary>
    internal async Task RunKeyLoopAsync(CancellationTokenSource cts, Action restoreControlC)
    {
        try
        {
            while (true)
            {
                ConsoleKeyInfo key;
                try
                {
                    key = ReadKey();
                }
                catch (InvalidOperationException)
                {
                    try { await Task.Delay(Timeout.Infinite, cts.Token); }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
                    return;
                }

                bool handled;
                try
                {
                    handled = HandleKey(key);
                }
                catch (Exception ex)
                {
                    // A typed commit (plain write, notes append, backend send)
                    // must not fault the key task and end a healthy run.
                    logger.LogError(ex, "Typed-input key handling failed");
                    handled = true;
                }

                if (!handled)
                {
                    restoreControlC();
                    return;
                }
            }
        }
        finally
        {
            restoreControlC();
        }
    }

    /// <summary>
    /// Handles one intercepted key. A single Ctrl+C interrupts the in-flight
    /// turn; a second press inside the quit window while that same turn is
    /// unresolved (or while an idle quit is armed) stops the run and returns
    /// false. Tab cycles pane focus, F2 toggles mute, and only then is the key
    /// offered to the input box, so typed input can never swallow them.
    /// </summary>
    internal bool HandleKey(ConsoleKeyInfo key)
    {
        if (key.Key == ConsoleKey.C && (key.Modifiers & ConsoleModifiers.Control) > 0)
        {
            var now = Clock();
            var armedAt = Interlocked.Read(ref _escalationAt);
            if (armedAt >= 0 && now - armedAt < QuitWindowMilliseconds)
            {
                logger.LogInformation(
                    "Second Ctrl+C while the turn was unresolved (or quit was armed): stopping Sancho.");
                // Spec AC7: quitting discards the draft. A single interrupt keeps it.
                display.Input.ClearDraft();
                return false;
            }

            HandleInterruptRequest(now);
            return true;
        }

        if (key.Key == ConsoleKey.Tab)
        {
            // Tab moves focus and is never consumed by the input row.
            display.CycleFocus();
            return true;
        }

        if (key.Key == MuteKey)
        {
            var now = Clock();
            var repeating = _lastMuteKeyTicks is { } last
                            && now - last < MuteRepeatWindowMilliseconds;
            // Slide the window on every F2 event, ignored or not: a held key
            // keeps arriving faster than the window, so it toggles exactly once
            // instead of again every window-length.
            _lastMuteKeyTicks = now;
            if (repeating)
                return true;

            _mute.Toggle();
            RenderMuteChange();
            return true;
        }

        HandleTypedKey(key);
        return true;
    }

    /// <summary>
    /// Applies one key to the input box when it is focused. Typed input is the
    /// last dispatch branch: Ctrl+C, Tab and F2 were handled above, so this
    /// can never consume the mute, interrupt or focus keys. When another pane
    /// is focused the key is left for that pane (F7 will bind Up/Down/Enter
    /// there), which keeps Enter's meaning unambiguous.
    /// </summary>
    private void HandleTypedKey(ConsoleKeyInfo key)
    {
        if (display.CurrentFocus != FocusPane.Input)
            return;

        var kind = TypedInput.Classify(key);
        switch (kind)
        {
            case TypedKeyKind.Insert:
                display.Input.Append(key.KeyChar);
                break;
            case TypedKeyKind.Backspace:
                display.Input.Backspace();
                break;
            case TypedKeyKind.Cancel:
                display.Input.ClearDraft();
                break;
            case TypedKeyKind.Submit:
                SubmitDraft();
                break;
            case TypedKeyKind.Ignored:
                break;
            default:
                // A new TypedKeyKind must be handled here; the enum-set pin test
                // fails first and this arm fails loudly instead of swallowing it.
                throw new UnreachableException($"Unhandled typed key kind: {kind}");
        }
    }

    /// <summary>
    /// Commits the draft as one completed utterance. Whitespace-only lines are
    /// discarded; a stopped assistant or an unavailable box keeps the draft and
    /// sends nothing. The box is cleared only when the funnel accepted the line.
    /// </summary>
    private void SubmitDraft()
    {
        var pending = display.Input.PendingText;
        if (pending is null)
        {
            display.Input.ClearDraft();
            return;
        }

        if (!display.Input.IsAvailable || _inputQueue.IsStopped)
        {
            display.Input.SetAvailable(false);
            return;
        }

        if (SubmitUtterance(pending, fromMic: true, sendNow: true))
            display.Input.ClearDraft();
        else
            display.Input.SetAvailable(false);
    }

    /// <summary>
    /// The one delivery path for a completed utterance, spoken or typed:
    /// meeting attribution, the plain-output line, the notes file, then either
    /// an immediate typed commit or the hold that releases a spoken batch once
    /// the user has finished. <paramref name="fromMic"/> is <c>true</c> for the
    /// user's own stream (microphone or typed), <c>false</c> for the system
    /// output. F7 will choose the target instance here.
    /// </summary>
    internal bool SubmitUtterance(string text, bool fromMic, bool sendNow = false)
    {
        if (MeetingMode)
            text = (fromMic ? "Me: " : "Others: ") + text;

        // The F5 plain contract: each finalized utterance prints once, notes
        // included, and the batch echo is suppressed below.
        if (display.IsPlain)
            display.History.AppendLine($"💬 {text}");

        if (NotesMode)
        {
            AppendNote(text);
            return true;
        }

        var line = new QueuedSpeech(text, fromMic, Interlocked.Increment(ref _nextPendingSequence));

        // A typed Enter is an explicit commit: it bypasses the hold and drains
        // ahead of held speech, never merged into the pending spoken batch.
        if (sendNow)
        {
            var accepted = _inputQueue.EnqueueCommit(line);
            if (!TryFlushBuffer())
                UpdateTranscript();
            return accepted;
        }

        var held = _hold.Accept(line, Clock());
        SignalHold();
        return held;
    }

    /// <summary>
    /// One Ctrl+C press: abandon the agent's in-flight turn, or arm the idle
    /// quit when there is none. The arm is recorded before
    /// <see cref="AgentService.Interrupt"/> so a terminal event processed during
    /// the call cannot be overwritten by a stale arm.
    /// </summary>
    private void HandleInterruptRequest(long now)
    {
        Interlocked.Exchange(ref _escalationAt, now);
        _suppressTurnOutput = true;

        if (agentService?.Interrupt() == true)
        {
            logger.LogInformation("Interrupted the in-flight assistant turn.");
            return;
        }

        // Nothing was in flight: keep the run alive and arm the double press.
        _suppressTurnOutput = false;
        display.History.AppendLine(
            "⏹ Nothing to interrupt — press Ctrl+C again to quit", Display.HistoryColor.Dim);
        logger.LogInformation("Ctrl+C with no in-flight turn: quit armed.");
    }

    /// <summary>
    /// Renders the single interruption marker for a stopped turn and returns the
    /// cue to the listening state. The queue is left untouched; the following
    /// <see cref="AgentEvent.Ready"/> flushes it as the next turn.
    /// </summary>
    private void RenderInterruptedTurn()
    {
        display.History.AppendLine("⏹ Interrupted", Display.HistoryColor.Dim);
        logger.LogInformation("Assistant turn interrupted.");
        SetHint(IdleHint, Display.HistoryColor.Dim);
        UpdateTranscript();
    }

    /// <summary>Reports the mute change and repaints the hint and status.</summary>
    private void RenderMuteChange()
    {
        display.History.AppendLine(
            _mute.IsMuted ? "🔇 Microphone muted" : "🎤 Microphone active",
            Display.HistoryColor.Dim);
        SetHint(IdleHint, Display.HistoryColor.Dim);
        UpdateTranscript();
        RenderStatus();
    }

    // ── Agent event consumer ───────────────────────────────────────

    internal async Task ConsumeAgentEventsAsync(
        IAsyncEnumerable<AgentEvent> events, CancellationTokenSource lifetime)
    {
        var ct = lifetime.Token;
        try
        {
            await foreach (var evt in events.WithCancellation(ct))
            {
                switch (evt)
                {
                    case AgentEvent.Ready:
                        EndTurnLifecycle();
                        _inputQueue.MarkReady();
                        SendDueUtterances();
                        break;

                    case AgentEvent.TurnStart:
                        ClearEscalation();
                        if (!_suppressTurnOutput)
                            display.History.AppendLine("🤖", Display.HistoryColor.Claude);
                        break;

                    case AgentEvent.AssistantText(var text):
                        if (!_suppressTurnOutput)
                            display.History.AppendLine(text, color: Display.HistoryColor.Claude);
                        break;

                    case AgentEvent.ToolUse(var name, var preview):
                        if (!_suppressTurnOutput)
                            display.History.AppendLine($"🔧 {name}: {preview}", Display.HistoryColor.Dim);
                        break;

                    case AgentEvent.ToolResult(var toolId, var isError):
                        if (!_suppressTurnOutput)
                            display.History.AppendLine(
                                $"tool {toolId}… {(isError ? "✗" : "✓")}",
                                color: Display.HistoryColor.Dim);
                        break;

                    case AgentEvent.TurnComplete:
                        EndTurnLifecycle();
                        break;

                    case AgentEvent.TurnInterrupted:
                        EndTurnLifecycle();
                        RenderInterruptedTurn();
                        break;

                    case AgentEvent.Status(var msg, _) when msg.StartsWith(
                        "[claude-code:unrecognized_model]", StringComparison.Ordinal):
                        // Claude Code's model-registry warning when a third-party backend
                        // model id (e.g. DeepSeek) is configured — benign, keep it out of
                        // the transcript but still available at Debug verbosity.
                        logger.LogDebug("Ignored agent stderr diagnostic: {Msg}", msg);
                        break;

                    case AgentEvent.Status(var msg, _):
                        if (!_suppressTurnOutput)
                            display.History.AppendLine(msg, Display.HistoryColor.Dim);
                        break;

                    case AgentEvent.Error(var msg):
                        // Always visible: a real failure must not be hidden by an
                        // interrupt. It does not clear suppression, so late output
                        // from the abandoned turn stays hidden.
                        logger.LogError("Agent error: {Msg}", msg);
                        display.History.AppendLine($"⚠ {msg}");
                        break;

                    default:
                        // A new AgentEvent case must be handled here; CS8509 does not
                        // protect switch statements, so this arm fails loudly instead
                        // of dropping the event silently.
                        throw new UnreachableException($"Unhandled agent event: {evt.GetType().Name}");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            _suppressTurnOutput = false;
            _inputQueue.Stop();
            CloseHold();
            // Nothing can be delivered now: show the box unavailable and keep
            // any draft instead of letting a commit vanish silently.
            display.Input.SetAvailable(false);
            if (!ct.IsCancellationRequested)
            {
                display.History.AppendLine("🛑 Assistant stopped — restart Sancho to resume.", Display.HistoryColor.Error);
                UpdateTranscript();
                lifetime.Cancel();
            }
        }
    }

    /// <summary>Clears the pending quit arm; every turn lifecycle event calls this.</summary>
    private void ClearEscalation() => Interlocked.Exchange(ref _escalationAt, -1);

    /// <summary>
    /// Resets the per-turn key state: a turn ending clears the quit arm and stops
    /// hiding the abandoned turn's output. Every terminal/ready event uses this so
    /// neither half can be forgotten.
    /// </summary>
    private void EndTurnLifecycle()
    {
        ClearEscalation();
        _suppressTurnOutput = false;
    }

    // ── Transcription loop ─────────────────────────────────────────

    private async Task RunTranscriptionLoopAsync(
        IAsyncEnumerable<byte[]> audioInput, CancellationTokenSource captureCts, CancellationToken ct)
        => await ConsumeTranscriptionEvents(
            transcriptionService.TranscribeAsync(audioInput, ct), captureCts, ct);

    /// <summary>Meeting mode: two sources, tagged events, same consumer.</summary>
    private async Task RunMeetingTranscriptionLoopAsync(
        IAsyncEnumerable<byte[]> micInput,
        IAsyncEnumerable<byte[]> loopbackInput,
        CancellationTokenSource captureCts,
        CancellationToken ct)
        => await ConsumeTranscriptionEvents(
            transcriptionService.TranscribeMeetingAsync(micInput, loopbackInput, ct), captureCts, ct);

    internal async Task ConsumeTranscriptionEvents(
        IAsyncEnumerable<TranscriptionEvent> events,
        CancellationTokenSource captureCts,
        CancellationToken ct)
    {
        // WithCancellation is required: the transcription service is an async
        // iterator with [EnumeratorCancellation], so its ct comes from here,
        // not from the TranscribeAsync argument. Without it, a stalled receive
        // can never be interrupted and Ctrl+C hangs in Task.WhenAll.
        await foreach (var evt in events.WithCancellation(ct))
        {
            switch (evt)
            {
                case TranscriptionEvent.Delta delta:
                    _currentDelta = (_currentDelta ?? "") + delta.Text;
                    UpdateTranscript();
                    break;

                case TranscriptionEvent.Completed completed:
                    _currentDelta = null;
                    SetHint(IdleHint, Display.HistoryColor.Dim);
                    var sentence = completed.Transcript.Trim();
                    if (!string.IsNullOrWhiteSpace(sentence))
                        SubmitUtterance(sentence, completed.FromMic);

                    UpdateTranscript();
                    SetStatus("transcription: connected", Display.HistoryColor.Ok);
                    break;

                case TranscriptionEvent.SpeechDetected speech:
                    // Activity lives in the hint line — the status label only
                    // ever shows the connection state (connected/reconnecting/
                    // failed), so it stays untouched here.
                    SetHint(ListeningHint(speech.FromMic), Display.HistoryColor.Ok);
                    _hold.NoteSpeechStarted(speech.FromMic);
                    SignalHold();
                    UpdateTranscript();
                    break;

                case TranscriptionEvent.Decoding decoding:
                    SetHint(TranscribingHint(decoding.FromMic), Display.HistoryColor.Ok);
                    _hold.NoteSpeechEnded(decoding.FromMic, Clock());
                    SignalHold();
                    UpdateTranscript();
                    break;

                case TranscriptionEvent.CandidateDropped dropped:
                    // The decode finished but the audio was judged non-speech
                    // (or was too short to decode): nothing is shown, sent or
                    // appended. The onset is closed and the silence restarts,
                    // so a noise burst cannot send held speech early.
                    _currentDelta = null;
                    SetHint(IdleHint, Display.HistoryColor.Dim);
                    _hold.NoteUtteranceDropped(dropped.FromMic, Clock());
                    SignalHold();
                    UpdateTranscript();
                    break;

                case TranscriptionEvent.Connected:
                    SetStatus("transcription: connected", Display.HistoryColor.Ok);
                    SetHint(IdleHint, Display.HistoryColor.Dim);
                    UpdateTranscript();
                    break;

                case TranscriptionEvent.Reconnecting(var msg):
                    logger.LogWarning("Transcription reconnect: {Message}", msg);
                    SetStatus("transcription: reconnecting", Display.HistoryColor.Warn);
                    _currentDelta = null; // the server lost its partial transcript too
                    SetHint(null, Display.HistoryColor.Dim);
                    UpdateTranscript();
                    display.History.AppendLine($"⚠ {msg}");
                    break;

                case TranscriptionEvent.Failed(var msg):
                    logger.LogError("Transcription failed: {Message}", msg);
                    SetStatus("transcription: failed", Display.HistoryColor.Error);
                    SetHint(null, Display.HistoryColor.Dim);
                    // A held batch stays visible but nothing more can be
                    // finalized into it; typed input keeps working.
                    CloseHold();
                    UpdateTranscript();
                    display.History.AppendLine($"🛑 {msg}", Display.HistoryColor.Error);
                    display.History.AppendLine(
                        "   Transcription stopped — restart Sancho to resume.",
                        Display.HistoryColor.Dim);
                    captureCts.Cancel();
                    break;

                default:
                    // A new transcription event must be handled here; CS8509
                    // does not protect switch statements, so this arm fails
                    // loudly instead of dropping the event silently.
                    throw new UnreachableException(
                        $"Unhandled transcription event: {evt.GetType().Name}");
            }
        }
    }

    /// <summary>
    /// Appends one transcribed utterance to the notes file (<c>--notes</c>
    /// mode). One line per utterance; failures warn but never kill the run.
    /// </summary>
    private void AppendNote(string text)
    {
        try
        {
            _notes!.WriteLine(text);
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            logger.LogError("Could not write notes: {Message}", ex.Message);
            display.History.AppendLine($"⚠ Could not write notes: {ex.Message}", Display.HistoryColor.Error);
        }
    }

    // ── Status bar ────────────────────────────────────────────────

    /// <summary>Sets the transcription-state part of the status bar; the live mic suffix is appended on render.</summary>
    private void SetStatus(string text, Display.HistoryColor color)
    {
        _statusBase = text;
        _statusColor = color;
        RenderStatus();
    }

    /// <summary>Sets the cue rendered where the next sentence will appear (null hides it).</summary>
    private void SetHint(string? text, Display.HistoryColor color)
    {
        _hintText = text;
        _hintColor = color;
        // The panel records the hint even on the plain path, where UpdateTranscript
        // (and its Set call) is skipped; the interactive Set then paints it.
        display.Transcript.SetHint(text, color);
    }

    /// <summary>Redraws the status bar: transcription state + live stream levels.</summary>
    internal void RenderStatus()
    {
        var muted = _mute.IsMuted;

        // No "no signal" text: silence shows as a flat meter; clipping
        // warns once in the history above. While muted the monitor sees no
        // audio, so its stale state is ignored and the live suffix is
        // replaced by a persistent muted indicator.
        if (!muted)
        {
            var clipped = micMonitor.IsClipped;
            if (clipped && !_clipWarned)
            {
                // One-time warning per observed clipping episode. The signal
                // alone cannot identify the microphone or hardware cause.
                _clipWarned = true;
                display.History.AppendLine(
                    "⚠ Microphone samples have repeatedly reached full scale (clipping). Lower the input volume or select another microphone.",
                    Display.HistoryColor.Warn);
            }
            else if (!clipped)
            {
                _clipWarned = false;
            }
        }

        // "me:" in meeting mode matches the hint vocabulary; single-stream
        // mode keeps the long-standing "mic:" label. The meters color
        // themselves (default/white); the outer color applies to the
        // connection label only, so it never changes with signal state.
        var meters = MicStatusSuffix(muted);
        if (MeetingMode)
            meters += $"   others: {LevelMeter(_othersMonitor.Level)}";
        display.Transcript.SetMeters(meters);
        display.Transcript.SetStatus(_statusBase, _statusColor);
    }

    /// <summary>
    /// The mic part of the status bar: the live meter, or a persistent muted
    /// indicator in its place. The default-colour prefix keeps the label from
    /// inheriting the connection-state colour in both branches.
    /// </summary>
    private string MicStatusSuffix(bool muted)
    {
        var meterLabel = MeetingMode ? "me:" : "mic:";
        var meter = muted ? "🔇 muted" : LevelMeter(micMonitor.Level);
        return $"{Display.HistoryColor.Default.Ansi}   {meterLabel} {meter}";
    }

    /// <summary>Re-renders the status bar at 10 Hz so the mic meter feels live and signal loss appears without any event.</summary>
    private async Task MonitorMicAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                RenderStatus();
                await Task.Delay(100, ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Maps a 0..1 level to a battery-style ramp meter: brackets and the
    /// unfilled shell render in the default (white) foreground, the filled
    /// portion in green. Empty = all white; full = all green.
    /// </summary>
    internal static string LevelMeter(double level)
    {
        const string ramp = "▁▂▃▄▅▆▇█";
        var db = 20 * Math.Log10(Math.Max(level, 1e-6));
        var t = Math.Clamp((db + 50) / 50, 0, 1);
        var filled = Math.Clamp((int)Math.Round(t * ramp.Length), 0, ramp.Length);
        var shell = ramp[filled..];

        var green = Display.HistoryColor.Ok.Ansi;
        var reset = Display.HistoryColor.Default.Ansi;
        return $"[{green}{ramp[..filled]}{reset}{shell}]{reset}";
    }

    // ── Transcript panel ───────────────────────────────────────────

    private void UpdateTranscript()
    {
        // Plain output prints at finalize; there is no pane to paint.
        if (display.IsPlain)
            return;

        Display.TranscriptLine[] lines;
        lock (_pendingGate)
        {
            // Held and queued lines in one arrival-ordered view: a released
            // older batch stays above newer held lines while the agent is busy.
            lines = _hold.Snapshot()
                .Concat(_inputQueue.Snapshot())
                .OrderBy(line => line.Sequence)
                .Select(line => new Display.TranscriptLine(
                    line.Text, SpeakerColor(line.FromMic, MeetingMode)))
                .ToArray();
        }

        display.Transcript.Set(lines, _currentDelta, _hintText, _hintColor);
    }

    /// <summary>
    /// Maps a stream identity to its transcript colour. Meeting mode gives each
    /// speaker a stable colour; every other mode renders plain. The display
    /// itself drops colour when stdout is redirected.
    /// </summary>
    internal static Display.HistoryColor? SpeakerColor(bool fromMic, bool meeting)
        => meeting
            ? (fromMic ? Display.HistoryColor.Me : Display.HistoryColor.Others)
            : null;

    // ── Buffer flush ───────────────────────────────────────────────

    internal bool TryFlushBuffer()
    {
        try
        {
            var batch = _inputQueue.TrySend(agentService!.Send);
            if (batch is null) return false;
            // Plain mode already printed each utterance at finalize; echoing the
            // batch here would duplicate it. Interactive mode moves the queued
            // lines from the queue strip into the chat pane.
            if (!display.IsPlain)
            {
                var colorize = MeetingMode;
                foreach (var line in batch)
                    display.History.AppendLine(
                        $"💬 {line.Text}",
                        SpeakerColor(line.FromMic, colorize));
            }
            UpdateTranscript();
            return true;
        }
        catch (InvalidOperationException ex)
        {
            logger.LogError(ex, "Assistant rejected buffered input");
            display.History.AppendLine($"⚠ Assistant could not accept input: {ex.Message}", Display.HistoryColor.Error);
            // Callers repaint on a false return; repainting here would render twice.
            return false;
        }
    }

    // ── Utterance hold ─────────────────────────────────────────────

    /// <summary>
    /// Moves every stream's due batch into the queue and sends the next
    /// message when the agent is ready. Peek then commit means a line accepted
    /// concurrently survives; <see cref="_pendingGate"/> keeps the two callers
    /// (wake loop and Ready) from enqueuing the same batch twice.
    /// </summary>
    internal void SendDueUtterances()
    {
        if (agentService is null)
            return; // --notes: nothing is sent

        var now = Clock();
        lock (_pendingGate)
        {
            // Mic first: a busy others stream never delays the user's batch.
            if (ReleaseDue(true, now))
                ReleaseDue(false, now);
        }

        if (!TryFlushBuffer())
            UpdateTranscript();
    }

    /// <summary>Enqueues one stream's due batch; closes the hold if the queue has stopped.</summary>
    private bool ReleaseDue(bool fromMic, long now)
    {
        if (_hold.PeekDue(fromMic, now) is not { } batch)
            return true;
        if (!_inputQueue.EnqueueUtterances(batch))
        {
            // The queue stopped: keep the lines visible and stop the loop
            // instead of spinning on an overdue stream.
            CloseHold();
            return false;
        }
        _hold.CommitDue(fromMic, batch);
        return true;
    }

    /// <summary>
    /// Waits to the earliest hold deadline (or for a change signal) and sends
    /// due batches. Computes before waiting and never sleeps for a negative
    /// duration: an already-overdue deadline sends immediately. Test seams
    /// (<see cref="HoldDelay"/>, <see cref="HoldLoopWaitCount"/>) replace the
    /// real wait.
    /// </summary>
    internal async Task RunHoldLoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested && !_hold.IsClosed)
            {
                var deadline = _hold.NextDeadline;
                if (deadline is null)
                {
                    Interlocked.Increment(ref HoldLoopWaitCount);
                    // No drain: a signal buffered before the read is delivered,
                    // and a stale one only costs one re-evaluation.
                    await _holdChanged.Reader.ReadAsync(ct);
                    continue;
                }

                var remaining = deadline.Value - Clock();
                if (remaining > 0)
                {
                    await HoldDelay(remaining, ct);
                    continue; // recompute; a mutation may have moved the deadline
                }

                SendDueUtterances(); // already overdue: never a negative delay
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (ChannelClosedException)
        {
            // The writer completed while the loop was waiting (abnormal exit).
        }
    }

    /// <summary>Wakes the hold loop without blocking; a full channel drops the write.</summary>
    private void SignalHold() => _holdChanged.Writer.TryWrite(true);

    /// <summary>Closes the hold and wakes the loop so it stops instead of waiting.</summary>
    internal void CloseHold()
    {
        // Serialize with the hold→queue handoff: a batch peeked just before a
        // failed transcription must not still be enqueued and sent (ADR-0011).
        // Monitor is reentrant, so ReleaseDue → CloseHold stays safe.
        lock (_pendingGate) _hold.Close();
        SignalHold();
    }
}
