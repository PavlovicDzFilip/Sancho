using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Sancho.Console.LocalCommands;
using Sancho.Console.Transcription;

namespace Sancho.Console.Orchestration;

public sealed class Orchestrator(
    AudioSourceFactory audioSourceFactory,
    LocalTranscriptionService transcriptionService,
    CliArgs cliArgs,
    AgentService? agentService,
    Display display,
    AudioLevelMonitor micMonitor,
    ILocalCommandRunner commandRunner,
    ILogger<Orchestrator> logger)
{
    // Most recent ~30 s of audio is kept in the channel: a disconnect outage
    // buffers recent speech for replay without growing memory forever.
    private const int BufferedAudioSeconds = 30;
    private const int AudioChunkMilliseconds = 100; // matches the capture sources' chunk size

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

    // Typed '!' commands wait here, apart from the agent queue, so a slow
    // command never delays a turn and a busy turn never delays the command.
    // One consumer runs them in issue order; the channel is unbounded so the
    // key loop never waits. It is completed only at shutdown.
    private readonly Channel<string> _localCommands = Channel.CreateUnbounded<string>(
        new UnboundedChannelOptions { SingleReader = true, SingleWriter = true });
    private readonly LocalCommand _localCommand = new(commandRunner, display);

    // True once the local lane is closed to new commands: shutdown has begun,
    // or the consumer gave up and completed the writer. A commit in the handoff
    // window is refused so the draft is kept instead of being silently dropped.
    private volatile bool _localLaneStopped;

    private readonly AudioLevelMonitor _othersMonitor = new();
    private string? _currentDelta;

    // The pending run of successive tool calls. Every mutation happens here on
    // the single agent-event consumer thread; the keyboard task only flips the
    // suppression flag and never touches the run.
    private readonly ToolCallRun _toolRun = new();

    // One mute per captured stream, owned by this run. Each gates its own
    // stream at the capture call site and drives the key toggle and status
    // rendering. The Others mute is only ever applied in meeting mode.
    private readonly StreamMute _micMute = new();
    private readonly StreamMute _othersMute = new();

    // Owns the interactive key loop and the raw-mode setting it changes.
    private readonly KeyboardInput _keyboard = new();

    // Test seam for the interrupt escalation window; the key reader has its own clock.
    internal Func<long> Clock { get; set; } = () => Environment.TickCount64;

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
    // that is still active and never tell the user to talk for a muted stream.
    // The four mic/Others combinations are composed in one table.
    private string IdleHint => MeetingMode
        ? MeetingIdleHint(_micMute.IsMuted, _othersMute.IsMuted)
        : SingleStreamIdleHint(_micMute.IsMuted);

    private static string MeetingIdleHint(bool micMuted, bool othersMuted) => (micMuted, othersMuted) switch
    {
        (false, false) => "🎤 Me · 🔊 Others — listening…",
        (true, false) => "🔇 Me muted — 🔊 Others still listening (F2 to unmute)",
        (false, true) => "🔊 Others muted — 🎤 Me still listening (F3 to unmute)",
        (true, true) => "🔇 Me and 🔊 Others muted (F2/F3 to unmute)",
    };

    private static string SingleStreamIdleHint(bool micMuted) => micMuted
        ? "🔇 Microphone muted — press F2 to unmute"
        : "🎤 Start talking…";

    /// <summary>True when the event's own stream is currently muted.</summary>
    private bool IsStreamMuted(bool fromMic) => fromMic ? _micMute.IsMuted : _othersMute.IsMuted;

    private string ListeningHint(bool fromMic)
    {
        // A muted stream is never described as listening; the composed idle
        // cue names the state of both streams instead.
        if (IsStreamMuted(fromMic))
            return IdleHint;
        return !MeetingMode
            ? "🎤 Listening — I'll transcribe when you pause"
            : fromMic
                ? "🎤 Me — listening; I'll transcribe when you pause"
                : "🔊 Others — listening; I'll transcribe when they pause";
    }

    private string TranscribingHint(bool fromMic)
    {
        if (IsStreamMuted(fromMic))
            return IdleHint;
        return !MeetingMode
            ? "⏳ Transcribing…"
            : fromMic
                ? "⏳ Transcribing Me…"
                : "⏳ Transcribing Others…";
    }

    /// <summary>The system-output stream's level tracker (test seam; no rendering side effects).</summary>
    internal AudioLevelMonitor OthersMonitor => _othersMonitor;

    /// <summary>The microphone mute for this run (test seam; no rendering side effects).</summary>
    internal StreamMute MicMute => _micMute;

    /// <summary>The Others-stream mute for this run (test seam; no rendering side effects).</summary>
    internal StreamMute OthersMute => _othersMute;

    /// <summary>The pending-speech queue (test seam; not production API).</summary>
    internal AgentInputQueue InputQueue => _inputQueue;

    /// <summary>
    /// Creates this run's capture sources: always the microphone, plus the
    /// system-output loopback with its own mute in meeting mode. A loopback
    /// creation failure disposes the already-built mic so a missing loopback
    /// never leaves a running microphone behind. The platform builders stay
    /// private; this is the seam a device-free test drives.
    /// </summary>
    internal (IAudioSource Mic, IAudioSource? Others) CreateAudioSources()
    {
        var mic = audioSourceFactory.Create(_micMute);
        if (!MeetingMode)
            return (mic, null);

        try
        {
            return (mic, audioSourceFactory.CreateLoopback(_othersMute));
        }
        catch
        {
            (mic as IDisposable)?.Dispose();
            throw;
        }
    }

    public async Task RunAsync(CancellationToken ct)
    {
        var (audioSource, loopback) = CreateAudioSources();
        // Both sources are owned here, immediately after creation, so an
        // exception during the remaining setup still releases both.
        using var audioSourceOwnership = audioSource as IDisposable;
        using var loopbackOwnership = loopback as IDisposable;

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

        Channel<byte[]>? loopbackChannel = null;
        if (loopback is not null)
        {
            loopbackChannel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(
                BufferedAudioSeconds * 1000 / AudioChunkMilliseconds)
            {
                FullMode = BoundedChannelFullMode.DropOldest,
                SingleWriter = true,
                SingleReader = true,
            });
        }

        // The workspace starts after source creation so the interactive
        // microphone picker paints in the normal terminal, never inside the
        // alternate screen. Its help lists only the controls and flags this
        // run actually has. A redirected-stdin run paints the reserved input
        // row as unavailable and reads no keys.
        display.InputRow.SetAvailable(_keyboard.IsAvailable);
        display.Start(WorkspaceHelp.Compose(cliArgs, _keyboard.IsAvailable));

        // Control hints live in the help panel now; the banner keeps only
        // mode-specific content.
        if (NotesMode)
        {
            var notesPath = Path.Combine(cliArgs.ResolveWorkingDirectory(),
                $"sancho-notes-{DateTime.Now:yyyy-MM-dd}.md");
            _notes = new StreamWriter(notesPath, append: true, Encoding.UTF8) { AutoFlush = true };
            display.History.AppendLine(
                $"📝 Transcribing to {Path.GetFileName(notesPath)} — the assistant is not involved.");
        }
        else
        {
            display.History.AppendLine("🎤 Live transcription + assistant started.");
        }

        if (MeetingMode)
            display.History.AppendLine("🎤 Me + 🔊 Others — meeting mode, lines labeled Me/Others.");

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

        // Finish setup before starting either capture. Missing loopback support
        // must not leave an already-running microphone. The factory wraps each
        // source in its stream's mute decorator; metering stays at the publish
        // boundary, so each meter sees its gated stream.
        var captureTask = audioSource.CaptureAsync(
            new LevelTrackedWriter(channel.Writer, micMonitor), captureCts.Token);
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
        var localCommandTask = ConsumeLocalCommandsAsync(cts.Token);

        void OnCancelKeyPress(object? sender, System.ConsoleCancelEventArgs e)
        {
            // Unix delivers Ctrl+C as SIGINT rather than a keystroke.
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

        System.Console.CancelKeyPress += OnCancelKeyPress;
        try
        {
            // Windows delivers Ctrl+C as a keystroke; Unix delivers it as SIGINT
            // (CancelKeyPress). Either path stops the run. The reader owns the
            // raw-mode setting it changes and restores it on exit.
            var keyTask = _keyboard.RunAsync(HandleCommand, cts.Token);

            var cancelTask = Task.Delay(Timeout.Infinite, cts.Token);
            await Task.WhenAny(keyTask, cancelTask);

            // Close the lane to new commits before cancellation is exposed: the
            // flag removes the window in which a late commit could be accepted
            // and then dropped. Completing the writer still ends the consumer.
            _localLaneStopped = true;
            await cts.CancelAsync();
            _localCommands.Writer.TryComplete();
            var shutdownTasks = new List<Task> { captureTask, transcribeTask, micTask, localCommandTask };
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
            _notes?.Dispose();
        }

        display.Complete();
    }

    /// <summary>
    /// Prints the resumed session's prior messages into chat in order before
    /// live content. Internal so the display contract can prove the ordering.
    /// </summary>
    internal void PrintContinuedSession()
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

    // ── Input command handling ────────────────────────────────────

    /// <summary>
    /// Handles one semantic input command. A single <see cref="InputCommand.InterruptOrQuit"/>
    /// interrupts the in-flight turn; a second one inside the quit window while
    /// that same turn is unresolved (or while an idle quit is armed) stops the
    /// run and returns false. <see cref="InputCommand.ToggleMicMute"/> toggles
    /// the mic mute; <see cref="InputCommand.ToggleOthersMute"/> toggles the
    /// Others stream in meeting mode and is a no-op elsewhere.
    /// <see cref="InputCommand.Ignore"/> is effect-free so it never becomes a
    /// home for behaviour with no producer.
    /// </summary>
    internal bool HandleCommand(InputCommand command)
    {
        switch (command)
        {
            case InputCommand.ToggleMicMute:
                _micMute.Toggle();
                RenderMuteChange(_micMute, "🔇 Microphone muted", "🎤 Microphone active");
                return true;

            case InputCommand.ToggleOthersMute:
                // F3 is bound mode-blind; outside meeting mode there is no
                // Others stream, so the intent has no effect at all.
                if (!MeetingMode)
                    return true;
                _othersMute.Toggle();
                RenderMuteChange(_othersMute, "🔇 Others muted", "🔊 Others active");
                return true;

            case InputCommand.InterruptOrQuit:
                var now = Clock();
                var armedAt = Interlocked.Read(ref _escalationAt);
                if (armedAt >= 0 && now - armedAt < QuitWindowMilliseconds)
                {
                    // Feedback belongs in the chat pane: the workspace owns the
                    // alternate screen, so a logger Information line would print
                    // outside the layout.
                    display.History.AppendLine("⏹ Stopping Sancho…", Display.HistoryColor.Dim);
                    logger.LogDebug(
                        "Second Ctrl+C while the turn was unresolved (or quit was armed): stopping Sancho.");
                    return false;
                }

                HandleInterruptRequest(now);
                return true;

            case InputCommand.Scroll scroll:
                display.Scroll(scroll.Target, scroll.Unit, scroll.Direction);
                return true;

            case InputCommand.InsertCharacter insert:
                display.InputRow.Append(insert.Character);
                return true;

            case InputCommand.RemoveLastCharacter:
                display.InputRow.RemoveLastCharacter();
                return true;

            case InputCommand.ClearDraft:
                display.InputRow.Clear();
                return true;

            case InputCommand.CommitDraft:
                CommitTypedDraft();
                return true;

            case InputCommand.Ignore:
                return true;

            default:
                // A new InputCommand case must be handled here; CS8509 does not
                // protect switch statements, so this arm fails loudly instead
                // of dropping the command silently.
                throw new UnreachableException($"Unhandled input command: {command.GetType().Name}");
        }
    }

    /// <summary>
    /// Classifies the input row's trimmed draft and routes it: ordinary text
    /// through the utterance funnel, <c>!</c> to the local command lane,
    /// <c>/</c> to the unbatched agent lane, or a prefix error. The draft is
    /// cleared only when delivery was accepted. An unavailable row or a refused
    /// send keeps the draft, so a stop/commit race cannot silently lose text. A
    /// failed delivery is logged, keeps the draft and never faults the key loop.
    /// </summary>
    internal void CommitTypedDraft()
    {
        if (!display.InputRow.Available)
            return;

        var pending = display.InputRow.PendingText;
        if (pending is null)
        {
            display.InputRow.Clear();
            return;
        }

        bool accepted;
        try
        {
            accepted = RouteTypedDraft(TypedCommand.Parse(pending));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // The commit was not confirmed, so the text stays. Retrying is safe;
            // see ADR-0011 for the duplicate window when the throwing send
            // already left the line queued.
            logger.LogError(ex, "Typed commit failed");
            return;
        }

        if (accepted)
        {
            display.InputRow.Clear();
            // A busy assistant has no Ready event, so the queue panel would
            // otherwise hide a typed commit that TryFlushBuffer did not send.
            UpdateTranscript();
        }
        else if (!NotesMode)
        {
            display.InputRow.SetAvailable(false);
        }
    }

    /// <summary>
    /// One switch over the closed <see cref="TypedCommand"/> union. Each case
    /// owns its delivery; a new case must be handled here and fails loudly
    /// rather than being dropped.
    /// </summary>
    private bool RouteTypedDraft(TypedCommand command) => command switch
    {
        TypedCommand.Ordinary ordinary => SubmitUtterance(ordinary.Text, fromMic: true),
        // TryWrite is O(1): the key loop never waits for a process. A stopped or
        // completed lane refuses the command so the draft is kept.
        TypedCommand.LocalExecution local =>
            !_localLaneStopped && _localCommands.Writer.TryWrite(local.Command),
        TypedCommand.AgentMessage agent => SubmitAgentCommand(agent.Message),
        TypedCommand.EmptyLocal => RenderPrefixError("⚠ Nothing to run after !"),
        TypedCommand.EmptyAgent => RenderPrefixError("⚠ Nothing to send after /"),
        TypedCommand.InvalidLocal => RenderPrefixError("⚠ Local commands must be one line"),
        _ => throw new UnreachableException($"Unhandled typed command: {command.GetType().Name}"),
    };

    /// <summary>
    /// Delivers one typed <c>/</c> message to the unbatched agent lane. It is
    /// never labelled, joined with speech or routed through the utterance
    /// funnel; notes mode has no agent and shows a dim error instead.
    /// </summary>
    private bool SubmitAgentCommand(string message)
    {
        if (NotesMode)
        {
            return RenderPrefixError("⚠ No agent in --notes mode — /commands need an agent");
        }

        if (!_inputQueue.AddVerbatim(message))
            return false;

        PresentQueuedLine(message, fromMic: true);
        return true;
    }

    /// <summary>Renders one dim prefix error and treats the draft as accepted.</summary>
    private bool RenderPrefixError(string message)
    {
        display.History.AppendLine(message, Display.HistoryColor.Dim);
        return true;
    }

    /// <summary>
    /// The single delivery funnel shared by a completed spoken utterance and an
    /// ordinary typed commit. It owns meeting labelling, notes writing, queue
    /// insertion, the plain echo and the flush, and decides acceptance before
    /// any output. Assumes a non-empty trimmed line. Returns false when delivery
    /// was refused, so the caller can keep the user's text.
    /// </summary>
    internal bool SubmitUtterance(string text, bool fromMic)
    {
        if (MeetingMode)
            text = (fromMic ? "Me: " : "Others: ") + text;

        if (NotesMode)
            return AppendNote(text);

        if (!_inputQueue.Add(text, fromMic))
            return false;

        PresentQueuedLine(text, fromMic);
        return true;
    }

    /// <summary>
    /// The shared presentation tail: plain output prints each line once at
    /// capture, then the queue flush runs. Ordinary lines and unbatched agent
    /// messages use the same speaker/plain decision.
    /// </summary>
    private void PresentQueuedLine(string text, bool fromMic)
    {
        if (display.IsPlain)
            display.History.AppendLine($"💬 {text}", SpeakerColor(fromMic, MeetingMode));

        TryFlushBuffer();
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
            // The press owns this line. Waiting for TurnInterrupted alone can
            // leave no feedback when a cancellation backend resolves the turn
            // as TurnComplete or shutdown drops the acknowledgement; not
            // rendering it on the event keeps the line exactly once.
            display.History.AppendLine("⏹ Interrupted", Display.HistoryColor.Dim);
            logger.LogDebug("Interrupted the in-flight assistant turn.");
            return;
        }

        // Nothing was in flight: keep the run alive and arm the double press.
        _suppressTurnOutput = false;
        display.History.AppendLine(
            "⏹ Nothing to interrupt — press Ctrl+C again to quit", Display.HistoryColor.Dim);
        logger.LogDebug("Ctrl+C with no in-flight turn: quit armed.");
    }

    /// <summary>
    /// Renders the single interruption marker for a stopped turn and returns the
    /// cue to the listening state. The queue is left untouched; the following
    /// <see cref="AgentEvent.Ready"/> flushes it as the next turn.
    /// </summary>
    private void RenderInterruptedTurn()
    {
        // The press already rendered the one marker, so the acknowledgement
        // must not add a second line; it only restores the listening cue.
        logger.LogDebug("Assistant turn interrupted.");
        SetHint(IdleHint, Display.HistoryColor.Dim);
        UpdateTranscript();
    }

    /// <summary>
    /// Reports one stream's mute change with a single dim line and repaints the
    /// hint and status from the composed state.
    /// </summary>
    private void RenderMuteChange(StreamMute mute, string mutedLine, string activeLine)
    {
        display.History.AppendLine(
            mute.IsMuted ? mutedLine : activeLine,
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
                // Every event except a tool event is a run boundary: close first,
                // so the run's line precedes the boundary event's own output.
                if (evt is not (AgentEvent.ToolUse or AgentEvent.ToolResult))
                    CloseToolRun();

                switch (evt)
                {
                    case AgentEvent.Ready:
                        EndTurnLifecycle();
                        _inputQueue.MarkReady();
                        TryFlushBuffer();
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
                            _toolRun.AddUse(name, preview);
                        break;

                    case AgentEvent.ToolResult(_, var isError):
                        if (!_suppressTurnOutput)
                            _toolRun.AddResult(isError);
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
            // Close (or discard, while suppression is still set) before the flag
            // clears, so a boundary flush and the end flush cannot double-emit.
            CloseToolRun();
            _suppressTurnOutput = false;
            _inputQueue.Stop();
            display.InputRow.SetAvailable(false);
            if (!ct.IsCancellationRequested)
            {
                display.History.AppendLine("🛑 Assistant stopped — restart Sancho to resume.", Display.HistoryColor.Error);
                UpdateTranscript();
                lifetime.Cancel();
            }
        }
    }

    // ── Local command consumer ─────────────────────────────────────

    /// <summary>
    /// Runs queued <c>!</c> commands one at a time in issue order. A failure
    /// from one command is logged and the loop continues, so one bad command
    /// cannot kill the lane. Only cancellation or writer completion ends it.
    /// Internal, like <see cref="ConsumeAgentEventsAsync"/>, so a headless test
    /// can drive the loop without the audio/transcription stack.
    /// </summary>
    internal async Task ConsumeLocalCommandsAsync(CancellationToken ct)
    {
        string workingDirectory;
        try
        {
            workingDirectory = cliArgs.ResolveWorkingDirectory();
        }
        catch (UsageError ex)
        {
            // The lane cannot run anything. Close it so later `!` commits are
            // refused and keep the user's draft instead of being accepted and
            // silently dropped.
            _localLaneStopped = true;
            _localCommands.Writer.TryComplete();
            logger.LogError("Cannot run local commands: {Message}", ex.Message);
            return;
        }

        try
        {
            await foreach (var command in _localCommands.Reader.ReadAllAsync(ct))
            {
                try
                {
                    await _localCommand.RunAsync(command, workingDirectory, ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    return;
                }
                catch (Exception ex)
                {
                    logger.LogError(ex, "Local command failed.");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }

    /// <summary>Clears the pending quit arm; every turn lifecycle event calls this.</summary>
    private void ClearEscalation() => Interlocked.Exchange(ref _escalationAt, -1);

    /// <summary>
    /// Emits the pending tool-call run at its boundary, or discards it while the
    /// turn's output is suppressed. Runs only on the agent-event consumer thread;
    /// <see cref="ToolCallRun.TryClose"/> empties the run so it cannot be emitted twice.
    /// </summary>
    private void CloseToolRun()
    {
        if (_suppressTurnOutput)
        {
            _toolRun.Discard();
            return;
        }

        if (_toolRun.TryClose(out var summary))
            display.History.AppendToolCall(summary);
    }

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

                    // Kept here because this refresh also covers an empty or
                    // hint-only completion, which the funnel never sees.
                    UpdateTranscript();
                    SetStatus("transcription: connected", Display.HistoryColor.Ok);
                    break;

                case TranscriptionEvent.SpeechDetected speech:
                    // Activity lives in the hint line — the status label only
                    // ever shows the connection state (connected/reconnecting/
                    // failed), so it stays untouched here.
                    SetHint(ListeningHint(speech.FromMic), Display.HistoryColor.Ok);
                    UpdateTranscript();
                    break;

                case TranscriptionEvent.Decoding decoding:
                    SetHint(TranscribingHint(decoding.FromMic), Display.HistoryColor.Ok);
                    UpdateTranscript();
                    break;

                case TranscriptionEvent.CandidateDropped:
                    // The decode finished but the audio was judged non-speech:
                    // nothing is shown, sent or appended, and the hint returns
                    // to the idle prompt instead of staying on "Transcribing…".
                    _currentDelta = null;
                    SetHint(IdleHint, Display.HistoryColor.Dim);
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
                    UpdateTranscript();
                    display.History.AppendLine($"🛑 {msg}", Display.HistoryColor.Error);
                    display.History.AppendLine(
                        "   Transcription stopped — restart Sancho to resume.",
                        Display.HistoryColor.Dim);
                    captureCts.Cancel();
                    break;
            }
        }
    }

    /// <summary>
    /// Appends one transcribed utterance to the notes file (<c>--notes</c>
    /// mode). One line per utterance; failures warn but never kill the run.
    /// </summary>
    private bool AppendNote(string text)
    {
        try
        {
            _notes!.WriteLine(text);
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            logger.LogError("Could not write notes: {Message}", ex.Message);
            display.History.AppendLine($"⚠ Could not write notes: {ex.Message}", Display.HistoryColor.Error);
            return false;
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
    }

    /// <summary>Redraws the status bar: transcription state + live stream levels.</summary>
    internal void RenderStatus()
    {
        var micMuted = _micMute.IsMuted;
        var othersMuted = MeetingMode && _othersMute.IsMuted;

        // No "no signal" text: silence shows as a flat meter; clipping
        // warns once in the history above. While muted the monitor sees no
        // audio, so its stale state is ignored and the live suffix is
        // replaced by a persistent muted indicator.
        if (!micMuted)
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
        // mode keeps the long-standing "mic:" label. Each stream renders its
        // own live meter or its muted indicator. The meters color themselves
        // (default/white); the outer color applies to the connection label
        // only, so it never changes with signal state.
        var suffix = StreamStatusSuffix(fromMic: true, micMuted);
        if (MeetingMode)
            suffix += StreamStatusSuffix(fromMic: false, othersMuted);

        // The redirected stream never emits the live meter; only the muted
        // indicators are part of its status text, and each prints when it
        // changes. The helper is bare so no ANSI leaks onto the plain path.
        var plain = _statusBase;
        if (micMuted)
            plain += "   " + MutedStatus(MicLabel);
        if (othersMuted)
            plain += "   " + MutedStatus("others");
        display.Transcript.SetStatus(_statusBase + suffix, plain, _statusColor);
    }

    private string MicLabel => MeetingMode ? "me" : "mic";

    private const string MutedIndicator = "🔇 muted";

    /// <summary>The bare muted text for one stream; the caller adds colour on the interactive path only.</summary>
    private static string MutedStatus(string label) => $"{label}: {MutedIndicator}";

    /// <summary>
    /// One stream's status suffix: its live meter, or a persistent muted
    /// indicator in its place. The default-colour prefix keeps the label from
    /// inheriting the connection-state colour in both branches.
    /// </summary>
    private string StreamStatusSuffix(bool fromMic, bool muted)
    {
        var label = fromMic ? MicLabel : "others";
        var monitor = fromMic ? micMonitor : _othersMonitor;
        var body = muted ? MutedStatus(label) : $"{label}: {LevelMeter(monitor.Level)}";
        return $"{Display.HistoryColor.Default.Ansi}   {body}";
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
        var lines = _inputQueue.Snapshot()
            .Select(line => new Display.TranscriptLine(
                line.Text, SpeakerColor(line.FromMic, MeetingMode)))
            .ToArray();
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

    internal void TryFlushBuffer()
    {
        try
        {
            var batch = _inputQueue.TrySend(agentService!.Send);
            if (batch is null) return;
            // Colourise the whole batch only when meeting mode is on and the
            // output is a real console; the plain path already printed each
            // utterance at capture, so it must not echo the batch again.
            var colorize = MeetingMode && !display.IsPlain;
            if (!display.IsPlain)
            {
                foreach (var line in batch)
                    display.History.AppendLine(
                        $"💬 {line.Text}",
                        SpeakerColor(line.FromMic, colorize));
            }
            UpdateTranscript();
        }
        catch (InvalidOperationException ex)
        {
            logger.LogError(ex, "Assistant rejected buffered input");
            display.History.AppendLine($"⚠ Assistant could not accept input: {ex.Message}", Display.HistoryColor.Error);
            UpdateTranscript();
        }
    }
}
