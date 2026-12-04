using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Sancho.Console.LocalCommands;
using Sancho.Console.Transcription;

namespace Sancho.Console.Orchestration;

/// <summary>
/// One agent's runtime: identity, directory, mode, backend, mic/Others gates,
/// the pending queue, and the notes/local/turn leaves below. It owns no shared
/// process state; Program (via the orchestrator) owns the run lifetime, and
/// disposing the workspace closes only its own leaves.
/// </summary>
internal sealed class AgentWorkspace : IDisposable
{
    private const string MutedIndicator = "🔇 muted";

    private readonly CliArgs _cliArgs;
    private readonly Display _display;
    private readonly AudioLevelMonitor _micMonitor;
    private readonly ILogger<AgentWorkspace> _logger;

    private string? _currentDelta;
    private string _statusBase = "";
    private Display.HistoryColor _statusColor = Display.HistoryColor.Warn;
    private bool _clipWarned;
    private string? _hintText;
    private Display.HistoryColor _hintColor = Display.HistoryColor.Dim;

    internal AgentWorkspace(
        string id,
        AgentService? agent,
        CliArgs cliArgs,
        Display display,
        AudioLevelMonitor micMonitor,
        ILocalCommandRunner commandRunner,
        ILogger<AgentWorkspace> logger,
        ILogger<LocalLane> laneLogger)
    {
        Id = id;
        Agent = agent;
        _cliArgs = cliArgs;
        _display = display;
        _micMonitor = micMonitor;
        _logger = logger;
        LocalLane = new LocalLane(
            commandRunner, display, id, cliArgs.ResolveWorkingDirectory, laneLogger);
    }

    internal string Id { get; }
    internal AgentService? Agent { get; }
    internal AgentInputQueue InputQueue { get; } = new();
    internal AudioLevelMonitor OthersMonitor { get; } = new();
    internal StreamMute MicMute { get; } = new();
    internal StreamMute OthersMute { get; } = new();
    internal TurnState TurnState { get; } = new();
    internal NotesFile Notes { get; } = new();
    internal LocalLane LocalLane { get; }

    /// <summary>True for <c>--notes</c>: no backend, notes file instead of chat.</summary>
    internal bool NotesMode => Agent is null;

    /// <summary>True for <c>--meeting</c>: mic + system output.</summary>
    internal bool MeetingMode => _cliArgs.Meeting;

    // ── Presentation push ─────────────────────────────────────────

    internal void AppendLine(string text, Display.HistoryColor? color = null)
        => _display.AppendLine(Id, text, color);

    internal void SetInputAvailable(bool available) => _display.SetInputAvailable(Id, available);

    internal void ClearTranscript() => _display.ClearTranscript(Id);

    internal void SetStatus(string text, Display.HistoryColor color)
    {
        _statusBase = text;
        _statusColor = color;
        RenderStatus();
    }

    internal void SetHint(string? text, Display.HistoryColor color)
    {
        // The pane's hint is written by UpdateTranscript's single SetTranscript
        // push, so hint and queue/delta change atomically under the render lock.
        _hintText = text;
        _hintColor = color;
    }

    // ── Startup ───────────────────────────────────────────────────

    /// <summary>Opens the dated notes file and announces it in chat.</summary>
    internal void OpenNotes()
    {
        var notesPath = Path.Combine(_cliArgs.ResolveWorkingDirectory(),
            $"sancho-notes-{DateTime.Now:yyyy-MM-dd}.md");
        Notes.Open(notesPath);
        AppendLine($"📝 Transcribing to {Path.GetFileName(notesPath)} — the assistant is not involved.");
    }

    /// <summary>
    /// Prints the resumed session's prior messages into chat in order before
    /// live content. Internal so the display contract can prove the ordering.
    /// </summary>
    internal void PrintContinuedSession()
    {
        // Show the full previous session, in order, untruncated.
        var messages = Agent!.GetSessionMessages();
        if (messages.Count == 0)
        {
            AppendLine("   (no prior session found)", Display.HistoryColor.Dim);
            return;
        }

        AppendLine("── Continuing session ──", Display.HistoryColor.Dim);
        foreach (var (isUser, text) in messages)
        {
            if (isUser)
                AppendLine($"💬 {text}");
            else
                AppendLine($"🤖 {text}", Display.HistoryColor.Claude);
        }
    }

    // ── Mutes ─────────────────────────────────────────────────────

    internal void ToggleMicMute()
    {
        MicMute.Toggle();
        RenderMuteChange(MicMute, "🔇 Microphone muted", "🎤 Microphone active");
    }

    internal void ToggleOthersMute()
    {
        // F3 is bound mode-blind; outside meeting mode there is no Others
        // stream, so the intent has no effect at all.
        if (!MeetingMode)
            return;

        OthersMute.Toggle();
        RenderMuteChange(OthersMute, "🔇 Others muted", "🔊 Others active");
    }

    /// <summary>
    /// Reports one stream's mute change with a single dim line and repaints the
    /// hint and status from the composed state.
    /// </summary>
    private void RenderMuteChange(StreamMute mute, string mutedLine, string activeLine)
    {
        AppendLine(mute.IsMuted ? mutedLine : activeLine, Display.HistoryColor.Dim);
        SetHint(IdleHint, Display.HistoryColor.Dim);
        UpdateTranscript();
        RenderStatus();
    }

    // ── Typed input ───────────────────────────────────────────────

    /// <summary>
    /// Classifies the input row's trimmed draft and routes it: ordinary text
    /// through the utterance funnel, <c>!</c> to the local lane, <c>/</c> to the
    /// unbatched agent lane, or a prefix error. The draft is cleared only when
    /// delivery was accepted. An unavailable row or a refused send keeps the
    /// draft, so a stop/commit race cannot silently lose text. A failed delivery
    /// is logged, keeps the draft and never faults the key loop.
    /// </summary>
    internal void CommitTypedDraft()
    {
        if (!_display.InputRow.Available)
            return;

        var pending = _display.InputRow.PendingText;
        if (pending is null)
        {
            _display.InputRow.Clear();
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
            _logger.LogError(ex, "Typed commit failed");
            return;
        }

        if (accepted)
        {
            _display.InputRow.Clear();
            // A busy assistant has no Ready event, so the queue panel would
            // otherwise hide a typed commit that TryFlushBuffer did not send.
            UpdateTranscript();
        }
        else if (!NotesMode)
        {
            SetInputAvailable(false);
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
        TypedCommand.LocalExecution local => LocalLane.TryPost(local.Command),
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
            return RenderPrefixError("⚠ No agent in --notes mode — /commands need an agent");

        if (!InputQueue.AddVerbatim(message))
            return false;

        PresentQueuedLine(message, fromMic: true);
        return true;
    }

    /// <summary>Renders one dim prefix error and treats the draft as accepted.</summary>
    private bool RenderPrefixError(string message)
    {
        AppendLine(message, Display.HistoryColor.Dim);
        return true;
    }

    // ── Speech funnel and flush ───────────────────────────────────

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

        if (!InputQueue.Add(text, fromMic))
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
        if (_display.IsPlain)
            AppendLine($"💬 {text}", Orchestrator.SpeakerColor(fromMic, MeetingMode));

        TryFlushBuffer();
    }

    internal void TryFlushBuffer()
    {
        try
        {
            var batch = InputQueue.TrySend(Agent!.Send);
            if (batch is null) return;
            // Colourise the whole batch only when meeting mode is on and the
            // output is a real console; the plain path already printed each
            // utterance at capture, so it must not echo the batch again.
            var colorize = MeetingMode && !_display.IsPlain;
            if (!_display.IsPlain)
            {
                foreach (var line in batch)
                    AppendLine($"💬 {line.Text}", Orchestrator.SpeakerColor(line.FromMic, colorize));
            }
            UpdateTranscript();
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Assistant rejected buffered input");
            AppendLine($"⚠ Assistant could not accept input: {ex.Message}", Display.HistoryColor.Error);
            UpdateTranscript();
        }
    }

    /// <summary>
    /// Appends one transcribed utterance to the notes file (<c>--notes</c>
    /// mode). One line per utterance; failures warn but never kill the run.
    /// </summary>
    private bool AppendNote(string text)
    {
        if (Notes.TryAppend(text, out var error))
            return true;

        _logger.LogError("Could not write notes: {Message}", error);
        AppendLine($"⚠ Could not write notes: {error}", Display.HistoryColor.Error);
        return false;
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
                        InputQueue.MarkReady();
                        TryFlushBuffer();
                        break;

                    case AgentEvent.TurnStart:
                        TurnState.ClearEscalation();
                        if (!TurnState.IsSuppressed)
                            AppendLine("🤖", Display.HistoryColor.Claude);
                        break;

                    case AgentEvent.AssistantText(var text):
                        if (!TurnState.IsSuppressed)
                            AppendLine(text, Display.HistoryColor.Claude);
                        break;

                    case AgentEvent.ToolUse(var name, var preview):
                        if (!TurnState.IsSuppressed)
                            TurnState.ToolRun.AddUse(name, preview);
                        break;

                    case AgentEvent.ToolResult(_, var isError):
                        if (!TurnState.IsSuppressed)
                            TurnState.ToolRun.AddResult(isError);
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
                        // model id (e.g., DeepSeek) is configured — benign, keep it out of
                        // the transcript but still available at Debug verbosity.
                        _logger.LogDebug("Ignored agent stderr diagnostic: {Msg}", msg);
                        break;

                    case AgentEvent.Status(var msg, _):
                        if (!TurnState.IsSuppressed)
                            AppendLine(msg, Display.HistoryColor.Dim);
                        break;

                    case AgentEvent.Error(var msg):
                        // Always visible: a real failure must not be hidden by an
                        // interrupt. It does not clear suppression, so late output
                        // from the abandoned turn stays hidden.
                        _logger.LogError("Agent error: {Msg}", msg);
                        AppendLine($"⚠ {msg}");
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
            TurnState.ClearSuppression();
            InputQueue.Stop();
            SetInputAvailable(false);
            if (!ct.IsCancellationRequested)
            {
                AppendLine("🛑 Assistant stopped — restart Sancho to resume.", Display.HistoryColor.Error);
                UpdateTranscript();
                lifetime.Cancel();
            }
        }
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
        _logger.LogDebug("Assistant turn interrupted.");
        SetHint(IdleHint, Display.HistoryColor.Dim);
        UpdateTranscript();
    }

    /// <summary>
    /// Emits the pending tool-call run at its boundary, or discards it while the
    /// turn's output is suppressed. Runs only on the agent-event consumer thread;
    /// <see cref="ToolCallRun.TryClose"/> empties the run so it cannot be emitted twice.
    /// </summary>
    private void CloseToolRun()
    {
        if (TurnState.IsSuppressed)
        {
            TurnState.ToolRun.Discard();
            return;
        }

        if (TurnState.ToolRun.TryClose(out var summary))
            _display.AppendToolCall(Id, summary);
    }

    /// <summary>
    /// Resets the per-turn key state: a turn ending clears the quit arm and stops
    /// hiding the abandoned turn's output. Every terminal/ready event uses this so
    /// neither half can be forgotten.
    /// </summary>
    private void EndTurnLifecycle()
    {
        TurnState.ClearEscalation();
        TurnState.ClearSuppression();
    }

    // ── Transcription consumer ────────────────────────────────────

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
                    _logger.LogWarning("Transcription reconnect: {Message}", msg);
                    SetStatus("transcription: reconnecting", Display.HistoryColor.Warn);
                    _currentDelta = null; // the server lost its partial transcript too
                    SetHint(null, Display.HistoryColor.Dim);
                    UpdateTranscript();
                    AppendLine($"⚠ {msg}");
                    break;

                case TranscriptionEvent.Failed(var msg):
                    _logger.LogError("Transcription failed: {Message}", msg);
                    SetStatus("transcription: failed", Display.HistoryColor.Error);
                    SetHint(null, Display.HistoryColor.Dim);
                    UpdateTranscript();
                    AppendLine($"🛑 {msg}", Display.HistoryColor.Error);
                    AppendLine("   Transcription stopped — restart Sancho to resume.",
                        Display.HistoryColor.Dim);
                    captureCts.Cancel();
                    break;

                default:
                    // A new TranscriptionEvent case must be handled here; the
                    // closed-union pin test fails first, and this arm fails
                    // loudly instead of dropping the event silently.
                    throw new UnreachableException(
                        $"Unhandled transcription event: {evt.GetType().Name}");
            }
        }
    }

    // ── Status bar ────────────────────────────────────────────────

    /// <summary>Redraws the status bar: transcription state + live stream levels.</summary>
    internal void RenderStatus()
    {
        var micMuted = MicMute.IsMuted;
        var othersMuted = MeetingMode && OthersMute.IsMuted;

        // No "no signal" text: silence shows as a flat meter; clipping
        // warns once in the history above. While muted the monitor sees no
        // audio, so its stale state is ignored and the live suffix is
        // replaced by a persistent muted indicator.
        if (!micMuted)
        {
            var clipped = _micMonitor.IsClipped;
            if (clipped && !_clipWarned)
            {
                // One-time warning per observed clipping episode. The signal
                // alone cannot identify the microphone or hardware cause.
                _clipWarned = true;
                AppendLine(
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
        _display.SetStatus(Id, _statusBase + suffix, plain, _statusColor);
    }

    private string MicLabel => MeetingMode ? "me" : "mic";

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
        var monitor = fromMic ? _micMonitor : OthersMonitor;
        var body = muted ? MutedStatus(label) : $"{label}: {Orchestrator.LevelMeter(monitor.Level)}";
        return $"{Display.HistoryColor.Default.Ansi}   {body}";
    }

    // ── Hints ─────────────────────────────────────────────────────

    // Stream-aware cue wording. In single-stream modes these are exactly the
    // strings the UI has always shown; in meeting mode they name the stream
    // that is still active and never tell the user to talk for a muted stream.
    // The four mic/Others combinations are composed in one table.
    internal string IdleHint => MeetingMode
        ? MeetingIdleHint(MicMute.IsMuted, OthersMute.IsMuted)
        : SingleStreamIdleHint(MicMute.IsMuted);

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
    private bool IsStreamMuted(bool fromMic) => fromMic ? MicMute.IsMuted : OthersMute.IsMuted;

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

    // ── Transcript panel ──────────────────────────────────────────

    internal void UpdateTranscript()
    {
        var lines = InputQueue.Snapshot()
            .Select(line => new Display.TranscriptLine(
                line.Text, Orchestrator.SpeakerColor(line.FromMic, MeetingMode)))
            .ToArray();
        _display.SetTranscript(Id, lines, _currentDelta, _hintText, _hintColor);
    }

    public void Dispose()
    {
        Notes.Dispose();
        LocalLane.Dispose();
    }
}
