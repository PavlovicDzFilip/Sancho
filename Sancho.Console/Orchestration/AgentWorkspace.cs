using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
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
    private enum AgentStatus
    {
        Ready,
        Working,
        Error,
        Stopped,
    }

    private const string MutedIndicator = "🔇 muted";

    private readonly Display _display;
    private readonly AudioLevelMonitor _micMonitor;
    private readonly ILogger<AgentWorkspace> _logger;

    private string? _currentDelta;
    private string _statusBase = "";
    private Display.HistoryColor _statusColor = Display.HistoryColor.Warn;
    private bool _clipWarned;
    private string? _hintText;
    private Display.HistoryColor _hintColor = Display.HistoryColor.Dim;
    private AgentStatus _rowStatus = AgentStatus.Ready;
    private string? _notesFileName;
    private readonly object _speechGate = new();
    private readonly SpeechHold _speechHold = new();
    private readonly Dictionary<bool, TranscriptionStreamMetrics> _speechMetrics = [];
    private bool _speechLimitReported;
    internal Func<long> SpeechClock { get; set; } = () => Environment.TickCount64;

    internal AgentWorkspace(
        AgentDescriptor descriptor,
        AgentService? agent,
        string directory,
        bool notesMode,
        bool subscribesToOthers,
        string? thread,
        StreamMute micMute,
        StreamMute othersMute,
        Display display,
        AudioLevelMonitor micMonitor,
        ILocalCommandRunner commandRunner,
        ILogger<AgentWorkspace> logger,
        ILogger<LocalLane> laneLogger)
    {
        Id = descriptor.Id;
        Descriptor = descriptor;
        Name = descriptor.DisplayName;
        Agent = agent;
        Directory = directory;
        NotesMode = notesMode;
        SubscribesToOthers = subscribesToOthers;
        Thread = thread;
        _display = display;
        _micMonitor = micMonitor;
        _logger = logger;
        MicMute = micMute;
        OthersMute = othersMute;
        LocalLane = new LocalLane(
            commandRunner, display, Id, ResolveDirectory, laneLogger);
    }

    /// <summary>The stable routing key: the unique entry name.</summary>
    internal string Id { get; }
    internal AgentDescriptor Descriptor { get; private set; }

    internal void InitializeDisplay() => UpdateRow(AgentStatus.Ready);

    /// <summary>The display name for this agent's pane.</summary>
    internal string Name { get; private set; }

    internal void Rename(string name)
    {
        Name = name;
        Descriptor = Descriptor with { DisplayName = name };
        _display.RenameAgent(Id, name);
    }

    /// <summary>The pinned or claimed backend session id; resume-only, never a routing key.</summary>
    internal string? Thread { get; }

    /// <summary>This agent's working directory (session store key and command lane root).</summary>
    internal string Directory { get; }

    /// <summary>The stable identifier used to route this workspace's transcription stream.</summary>
    internal string StreamId => Id;

    internal AgentService? Agent { get; }
    internal AgentInputQueue InputQueue { get; } = new();
    internal AudioLevelMonitor OthersMonitor { get; } = new();
    internal StreamMute MicMute { get; }
    internal StreamMute OthersMute { get; }
    internal TurnState TurnState { get; } = new();
    internal NotesFile Notes { get; } = new();
    internal LocalLane LocalLane { get; }

    /// <summary>True once the backend failed or was unavailable at startup.</summary>
    internal bool IsFailed { get; private set; }

    /// <summary>True for a roster notes entry: no backend, notes file instead of chat.</summary>
    internal bool NotesMode { get; }

    /// <summary>True when this agent has an Others stream (meeting mode until P2 subscriptions).</summary>
    internal bool SubscribesToOthers { get; }

    /// <summary>Raised on the consumer thread when a turn reaches its terminal event or Ready.</summary>
    internal event Action? TurnEnded;
    internal event Action? FailedEvent;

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

    /// <summary>
    /// The lane's command root. A directory that vanished since startup makes
    /// the lane give up (and refuse later <c>!</c> commits) instead of silently
    /// running in the wrong place.
    /// </summary>
    private string ResolveDirectory()
    {
        if (!System.IO.Directory.Exists(Directory))
            throw new Cli.UsageError($"Directory '{Directory}' does not exist.");
        return Directory;
    }

    /// <summary>Opens the dated notes file without touching the display.</summary>
    internal void PrepareNotes()
    {
        var notesPath = Path.Combine(Directory, $"sancho-notes-{DateTime.Now:yyyy-MM-dd}.md");
        Notes.Open(notesPath);
        _notesFileName = Path.GetFileName(notesPath);
    }

    internal void AnnounceNotesOpened()
        => AppendLine($"ðŸ“ Transcribing to {_notesFileName} â€” the assistant is not involved.");

    /// <summary>Opens the dated notes file and announces it in chat.</summary>
    internal void OpenNotes()
    {
        var notesPath = Path.Combine(Directory, $"sancho-notes-{DateTime.Now:yyyy-MM-dd}.md");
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

    /// <summary>
    /// Marks this agent unavailable: stop its queue and lane, close its notes
    /// writer, refuse input and show an error row. Other agents keep running;
    /// the process does not restart it.
    /// </summary>
    internal void Fail(string message)
    {
        if (IsFailed)
            return;
        IsFailed = true;
        FailedEvent?.Invoke();
        LocalLane.Dispose();
        Notes.Dispose();
        StopInput(AgentStatus.Error);
        SetStatus("assistant: stopped", Display.HistoryColor.Error);
        AppendLine($"🛑 {message}", Display.HistoryColor.Error);
        UpdateTranscript();
        TurnEnded?.Invoke();
    }

    // ── Mutes ─────────────────────────────────────────────────────

    internal void ToggleMicMute()
    {
        MicMute.Toggle();
        RenderMuteChange(MicMute, "🔇 Microphone muted", "🎤 Microphone active");
    }

    internal void ToggleOthersMute()
    {
        // F3 is bound mode-blind; without an Others stream the intent has no
        // effect at all.
        if (!SubscribesToOthers)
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
        UpdateRow(_rowStatus);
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
        TypedCommand.Ordinary ordinary => SubmitUtterance(ordinary.Text, fromMic: true, isTyped: true),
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
            return RenderPrefixError("⚠ No agent — this agent is in notes mode");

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
    internal bool SubmitUtterance(string text, bool fromMic, bool isTyped = false)
    {
        if (SubscribesToOthers)
            text = (fromMic ? "Me: " : "Others: ") + text;

        if (NotesMode)
            return AppendNote(text);

        if (isTyped)
        {
            if (!InputQueue.AddTyped(text))
                return false;
        }
        else
        {
            lock (_speechGate)
                AddHeldSpeech(text, fromMic);
        }

        PresentQueuedLine(text, fromMic);
        return true;
    }

    private bool SubmitCompletedSpeech(string text, bool fromMic)
    {
        text = SubscribesToOthers ? (fromMic ? "Me: " : "Others: ") + text : text;
        if (NotesMode) return AppendNote(text);

        lock (_speechGate)
        {
            _speechHold.Completed(fromMic, SpeechClock());
            AddHeldSpeech(text, fromMic);
        }
        PresentQueuedLine(text, fromMic);
        return true;
    }

    // Caller holds _speechGate. The hold owns the same 100-line policy as the
    // former speech queue, so typed commits never consume speech capacity.
    private void AddHeldSpeech(string text, bool fromMic)
    {
                if (_speechHold.Snapshot().Length >= AgentInputQueue.SpeechCapacity)
        {
            _speechHold.RemoveOldest();
                    if (!_speechLimitReported)
                    {
                        AppendLine("? queue full", Display.HistoryColor.Dim);
                        _speechLimitReported = true;
                    }
        }
        _speechHold.Add(text, fromMic, SpeechClock());
    }

    /// <summary>
    /// The shared presentation tail: plain output prints each line once at
    /// capture, then the queue flush runs. Ordinary lines and unbatched agent
    /// messages use the same speaker/plain decision.
    /// </summary>
    private void PresentQueuedLine(string text, bool fromMic)
    {
        if (_display.IsPlain)
            AppendLine($"💬 {text}", Orchestrator.SpeakerColor(fromMic, SubscribesToOthers));

        TryFlushBuffer();
    }

    internal void SetStreamMetrics(bool fromMic, TranscriptionStreamMetrics metrics)
        => _speechMetrics[fromMic] = metrics;

    internal void MarkReady()
    {
        InputQueue.MarkReady();
        _speechLimitReported = false;
    }

    internal void TickSpeechHold() => TryFlushBuffer();

    internal void TryFlushBuffer()
    {
        try
        {
            var typed = InputQueue.TrySendTyped(Agent!.Send);
            if (typed is not null)
            {
                if (!_display.IsPlain)
                    foreach (var line in typed)
                        AppendLine($"💬 {line.Text}", Orchestrator.SpeakerColor(line.FromMic, SubscribesToOthers));
                UpdateTranscript();
                return;
            }
            QueuedItem.Speech[]? batch = null;
            lock (_speechGate)
            {
                foreach (var fromMic in new[] { true, false })
                {
                    var speech = _speechHold.For(fromMic);
                    if (speech.Length == 0 || !_speechHold.IsDue(fromMic, SpeechClock())) continue;
                    if (_speechMetrics.TryGetValue(fromMic, out var metrics) && (metrics.QueuedChunks > 0 || metrics.ActiveDecodes > 0)) continue;
                    if (!InputQueue.TrySendSpeech(speech, Agent.Send)) continue;
                    _speechHold.Remove(fromMic);
                    batch = speech;
                    break;
                }
            }
            if (batch is null) return;
            // Colourise the whole batch only when meeting mode is on and the
            // output is a real console; the plain path already printed each
            // utterance at capture, so it must not echo the batch again.
            var colorize = SubscribesToOthers && !_display.IsPlain;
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
                        UpdateRow(AgentStatus.Ready);
                        MarkReady();
                        TryFlushBuffer();
                        break;

                    case AgentEvent.TurnStart:
                        UpdateRow(AgentStatus.Working);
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
                        UpdateRow(AgentStatus.Error);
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
            if (!ct.IsCancellationRequested)
            {
                // This agent failed; the process and every other agent keep
                // running. The workspace is not restarted.
                Fail("Assistant stopped — restart Sancho to resume.");
                lifetime.Cancel();
            }
            else
            {
                StopInput(AgentStatus.Stopped);
            }
        }
    }

    /// <summary>Stops accepting input and records the row's terminal status.</summary>
    private void StopInput(AgentStatus status)
    {
        InputQueue.Stop();
        SetInputAvailable(false);
        UpdateRow(status);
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
    /// Resets the per-turn key state: a turn ending stops hiding the abandoned
    /// turn's output and lets the run owner clear the quit arm only when this
    /// was its target. Every terminal/ready event uses this so neither half can
    /// be forgotten.
    /// </summary>
    private void EndTurnLifecycle()
    {
        TurnState.ClearSuppression();
        TurnEnded?.Invoke();
    }

    // ── Transcription consumer ────────────────────────────────────

    /// <summary>
    /// Applies one transcription event to this agent's pane. The orchestrator
    /// owns the single stream and routes every event to the selected workspace
    /// until P2 fans capture out per agent.
    /// </summary>
    internal void ApplyTranscriptionEvent(
        TranscriptionEvent evt, CancellationTokenSource captureCts)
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
                    SubmitCompletedSpeech(sentence, completed.FromMic);

                // Kept here because this refresh also covers an empty or
                // hint-only completion, which the funnel never sees.
                UpdateTranscript();
                SetStatus("transcription: connected", Display.HistoryColor.Ok);
                break;

            case TranscriptionEvent.SpeechDetected speech:
                lock (_speechGate) _speechHold.SpeechDetected(speech.FromMic);
                // Activity lives in the hint line — the status label only
                // ever shows the connection state (connected/reconnecting/
                // failed), so it stays untouched here.
                SetHint(ListeningHint(speech.FromMic), Display.HistoryColor.Ok);
                UpdateTranscript();
                break;

            case TranscriptionEvent.Decoding decoding:
                lock (_speechGate) _speechHold.Decoding(decoding.FromMic, SpeechClock());
                SetHint(TranscribingHint(decoding.FromMic), Display.HistoryColor.Ok);
                UpdateTranscript();
                break;

            case TranscriptionEvent.CandidateDropped dropped:
                lock (_speechGate) _speechHold.CandidateDropped(dropped.FromMic, SpeechClock());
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

    // ── Status bar ────────────────────────────────────────────────

    /// <summary>Redraws the status bar: transcription state + live stream levels.</summary>
    internal void RenderStatus()
    {
        var micMuted = MicMute.IsMuted;
        var othersMuted = SubscribesToOthers && OthersMute.IsMuted;

        // The meter is attached before per-agent gates, so it remains live
        // while this workspace is muted. Clipping still describes the
        // physical input and warns once per observed episode.
        if (_micMonitor.IsClipped)
        {
            if (!_clipWarned)
            {
                // One-time warning per observed clipping episode. The signal
                // alone cannot identify the microphone or hardware cause.
                _clipWarned = true;
                AppendLine(
                    "⚠ Microphone samples have repeatedly reached full scale (clipping). Lower the input volume or select another microphone.",
                    Display.HistoryColor.Warn);
            }
        }
        else
            _clipWarned = false;

        // "me:" in meeting mode matches the hint vocabulary; single-stream
        // mode keeps the long-standing "mic:" label. Each stream renders its
        // own live meter or its muted indicator. The meters color themselves
        // (default/white); the outer color applies to the connection label
        // only, so it never changes with signal state.
        var suffix = StreamStatusSuffix(fromMic: true, micMuted);
        if (SubscribesToOthers)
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

    private string MicLabel => SubscribesToOthers ? "me" : "mic";

    /// <summary>The bare muted text for one stream; the caller adds colour on the interactive path only.</summary>
    private static string MutedStatus(string label) => $"{label}: {MutedIndicator}";

    /// <summary>
    /// One stream's physical meter plus this workspace's delivery state. The
    /// default-colour prefix keeps the label from inheriting connection color.
    /// </summary>
    private string StreamStatusSuffix(bool fromMic, bool muted)
    {
        var label = fromMic ? MicLabel : "others";
        var monitor = fromMic ? _micMonitor : OthersMonitor;
        var body = muted
            ? $"{MutedStatus(label)} {Orchestrator.LevelMeter(monitor.Level)}"
            : $"{label}: {Orchestrator.LevelMeter(monitor.Level)}";
        return $"{Display.HistoryColor.Default.Ansi}   {body}";
    }

    // ── Hints ─────────────────────────────────────────────────────

    // Stream-aware cue wording. In single-stream modes these are exactly the
    // strings the UI has always shown; in meeting mode they name the stream
    // that is still active and never tell the user to talk for a muted stream.
    // The four mic/Others combinations are composed in one table.
    internal string IdleHint => SubscribesToOthers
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
        return !SubscribesToOthers
            ? "🎤 Listening — I'll transcribe when you pause"
            : fromMic
                ? "🎤 Me — listening; I'll transcribe when you pause"
                : "🔊 Others — listening; I'll transcribe when they pause";
    }

    private string TranscribingHint(bool fromMic)
    {
        if (IsStreamMuted(fromMic))
            return IdleHint;
        return !SubscribesToOthers
            ? "⏳ Transcribing…"
            : fromMic
                ? "⏳ Transcribing Me…"
                : "⏳ Transcribing Others…";
    }

    // ── Roster row ────────────────────────────────────────────────

    private void UpdateRow(AgentStatus status)
    {
        _rowStatus = status;
        var others = SubscribesToOthers
            ? (OthersMute.IsMuted ? OthersSubscription.Muted : OthersSubscription.Live)
            : OthersSubscription.NotSubscribed;
        _display.SetAgentRow(Id, new AgentRowState(MicMute.IsMuted, others));
    }

    // ── Transcript panel ──────────────────────────────────────────

    internal void UpdateTranscript()
    {
        QueuedItem.Speech[] held;
        lock (_speechGate) held = _speechHold.Snapshot();
        var lines = InputQueue.Snapshot().Concat(held)
            .Select(line => new Display.TranscriptLine(
                line.Text, Orchestrator.SpeakerColor(line.FromMic, SubscribesToOthers)))
            .ToArray();
        _display.SetTranscript(Id, lines, _currentDelta, _hintText, _hintColor);
    }

    public void Dispose()
    {
        Notes.Dispose();
        LocalLane.Dispose();
    }
}
