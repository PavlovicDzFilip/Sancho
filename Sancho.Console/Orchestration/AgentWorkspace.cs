using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Input;
using Sancho.Console.LocalCommands;
using Sancho.Console.Transcription;

namespace Sancho.Console.Orchestration;

internal sealed class AgentWorkspace : IDisposable
{
    private enum AgentStatus
    {
        Ready,
        Working,
        Error,
        Stopped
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
    private readonly Lock _speechGate = new();
    private readonly SpeechHold _speechHold = new();
    private readonly Dictionary<bool, TranscriptionStreamMetrics> _speechMetrics = [];
    private bool _speechLimitReported;
    internal Func<long> SpeechClock { get; set; } = () => Environment.TickCount64;

    internal AgentWorkspace(
        AgentDescriptor descriptor,
        AgentService? agent,
        string directory,
        bool subscribesToOthers,
        string? thread,
        StreamMute micMute,
        StreamMute othersMute,
        Display display,
        AudioLevelMonitor micMonitor,
        ILocalCommandRunner commandRunner,
        ILoggerFactory loggerFactory)
    {
        Id = descriptor.Id;
        Descriptor = descriptor;
        Name = descriptor.DisplayName;
        Agent = agent;
        Directory = directory;
        SubscribesToOthers = subscribesToOthers;
        Thread = thread;
        _display = display;
        _micMonitor = micMonitor;
        _logger = loggerFactory.CreateLogger<AgentWorkspace>();
        MicMute = micMute;
        OthersMute = othersMute;
        LocalLane = new LocalLane(
            commandRunner, display, Id, ResolveDirectory, loggerFactory.CreateLogger<LocalLane>());
    }


    internal string Id { get; }
    internal AgentDescriptor Descriptor { get; private set; }

    internal void InitializeDisplay() => UpdateRow(AgentStatus.Ready);


    internal string Name { get; private set; }

    internal void Rename(string name)
    {
        Name = name;
        Descriptor = Descriptor with { DisplayName = name };
        _display.RenameAgent(Id, name);
    }


    internal string? Thread { get; }


    internal string Directory { get; }


    internal string StreamId => Id;

    internal AgentService? Agent { get; }
    internal AgentInputQueue InputQueue { get; } = new();
    internal AudioLevelMonitor OthersMonitor { get; } = new();
    internal StreamMute MicMute { get; }
    internal StreamMute OthersMute { get; }
    internal TurnState TurnState { get; } = new();
    internal LocalLane LocalLane { get; }


    internal bool IsFailed { get; private set; }


    internal bool SubscribesToOthers { get; private set; }

    internal void SetOthersSubscription(bool subscribed)
    {
        SubscribesToOthers = subscribed;
        SetHint(IdleHint, Display.HistoryColor.Dim);
        UpdateTranscript();
    }


    internal event Action? TurnEnded;

    internal event Action? TurnCompleted;
    internal event Action? FailedEvent;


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
        _hintText = text;
        _hintColor = color;
    }


    private string ResolveDirectory()
    {
        if (!System.IO.Directory.Exists(Directory))
            throw new Exception($"Directory '{Directory}' not found");
        return Directory;
    }


    internal void PrintContinuedSession()
    {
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


    internal void Fail(string message)
    {
        if (IsFailed)
            return;
        IsFailed = true;
        FailedEvent?.Invoke();
        LocalLane.Dispose();
        StopInput(AgentStatus.Error);
        SetStatus("assistant: stopped", Display.HistoryColor.Error);
        AppendLine($"🛑 {message}", Display.HistoryColor.Error);
        UpdateTranscript();
        TurnEnded?.Invoke();
    }


    internal void ToggleMicMute()
    {
        MicMute.Toggle();
        RenderMuteChange(MicMute, "🔇 Microphone muted", "🎤 Microphone active");
    }

    internal void ToggleOthersMute()
    {
        if (!SubscribesToOthers)
            return;

        OthersMute.Toggle();
        RenderMuteChange(OthersMute, "🔇 Others muted", "🔊 Others active");
    }


    private void RenderMuteChange(StreamMute mute, string mutedLine, string activeLine)
    {
        AppendLine(mute.IsMuted ? mutedLine : activeLine, Display.HistoryColor.Dim);
        UpdateRow(_rowStatus);
        SetHint(IdleHint, Display.HistoryColor.Dim);
        UpdateTranscript();
        RenderStatus();
    }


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
            _logger.LogError(ex, "Typed commit failed");
            return;
        }

        if (accepted)
        {
            _display.InputRow.Clear();


            UpdateTranscript();
        }
        else
        {
            SetInputAvailable(false);
        }
    }


    private bool RouteTypedDraft(TypedCommand command) => command switch
    {
        TypedCommand.Ordinary ordinary => SubmitUtterance(ordinary.Text, fromMic: true, isTyped: true),


        TypedCommand.LocalExecution local => LocalLane.TryPost(local.Command),
        TypedCommand.AgentMessage agent => SubmitAgentCommand(agent.Message),
        TypedCommand.EmptyLocal => RenderPrefixError("⚠ Nothing to run after !"),
        TypedCommand.EmptyAgent => RenderPrefixError("⚠ Nothing to send after /"),
        TypedCommand.InvalidLocal => RenderPrefixError("⚠ Local commands must be one line"),
        _ => throw new UnreachableException($"Unhandled typed command: {command.GetType().Name}")
    };


    private bool SubmitAgentCommand(string message)
    {
        if (!InputQueue.AddVerbatim(message))
            return false;

        TryFlushBuffer();
        return true;
    }


    private bool RenderPrefixError(string message)
    {
        AppendLine(message, Display.HistoryColor.Dim);
        return true;
    }


    internal bool SubmitUtterance(string text, bool fromMic, bool isTyped = false)
    {
        if (IsFailed) return false;
        if (SubscribesToOthers)
            text = (fromMic ? "Me: " : "Others: ") + text;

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

        TryFlushBuffer();
        return true;
    }

    private void SubmitCompletedSpeech(string text, bool fromMic)
    {
        text = SubscribesToOthers ? (fromMic ? "Me: " : "Others: ") + text : text;

        lock (_speechGate)
        {
            _speechHold.Completed(fromMic, SpeechClock());
            AddHeldSpeech(text, fromMic);
        }

        TryFlushBuffer();
    }


    private void AddHeldSpeech(string text, bool fromMic)
    {
        if (_speechHold.Count >= AgentInputQueue.SpeechCapacity)
        {
            _speechHold.RemoveOldest();
            if (!_speechLimitReported)
            {
                AppendLine("⚠ queue full", Display.HistoryColor.Dim);
                _speechLimitReported = true;
            }
        }

        _speechHold.Add(text, fromMic, SpeechClock());
    }

    internal void SetStreamMetrics(bool fromMic, TranscriptionStreamMetrics metrics)
        => _speechMetrics[fromMic] = metrics;

    internal void MarkReady()
    {
        InputQueue.MarkReady();
        _speechLimitReported = false;
    }

    internal void TickSpeechHold()
    {
        if (!IsFailed && InputQueue.IsReady) TryFlushBuffer();
    }

    internal void TryFlushBuffer()
    {
        try
        {
            var typed = InputQueue.TrySendTyped(Agent!.Send) ?? InputQueue.TrySend(Agent.Send);
            if (typed is not null)
            {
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
                    if (_speechMetrics.TryGetValue(fromMic, out var metrics) &&
                        (metrics.QueuedChunks > 0 || metrics.ActiveDecodes > 0)) continue;
                    if (!InputQueue.TrySendSpeech(speech, Agent.Send)) continue;
                    _speechHold.Remove(fromMic);
                    batch = speech;
                    break;
                }
            }

            if (batch is null) return;
            foreach (var line in batch)
                AppendLine($"💬 {line.Text}", Orchestrator.SpeakerColor(line.FromMic, SubscribesToOthers));
            UpdateTranscript();
        }
        catch (InvalidOperationException ex)
        {
            _logger.LogError(ex, "Assistant rejected buffered input");
            AppendLine($"⚠ Assistant could not accept input: {ex.Message}", Display.HistoryColor.Error);
            UpdateTranscript();
        }
    }


    internal async Task ConsumeAgentEventsAsync(
        IAsyncEnumerable<AgentEvent> events, CancellationTokenSource lifetime)
    {
        var ct = lifetime.Token;
        try
        {
            await foreach (var evt in events.WithCancellation(ct))
            {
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
                        TurnCompleted?.Invoke();
                        break;

                    case AgentEvent.TurnInterrupted:
                        EndTurnLifecycle();
                        RenderInterruptedTurn();
                        break;

                    case AgentEvent.Status(var msg, _) when msg.StartsWith(
                        "[claude-code:unrecognized_model]", StringComparison.Ordinal):


                        _logger.LogDebug("Ignored agent stderr diagnostic: {Msg}", msg);
                        break;

                    case AgentEvent.Status(var msg, _):
                        if (!TurnState.IsSuppressed)
                            AppendLine(msg, Display.HistoryColor.Dim);
                        break;

                    case AgentEvent.Error(var msg):


                        UpdateRow(AgentStatus.Error);
                        AppendLine($"⚠ {msg}");
                        break;

                    default:


                        throw new UnreachableException($"Unhandled agent event: {evt.GetType().Name}");
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            CloseToolRun();
            TurnState.ClearSuppression();
            if (!ct.IsCancellationRequested)
            {
                Fail("Assistant stopped — restart Sancho to resume.");
                await lifetime.CancelAsync();
            }
            else
            {
                StopInput(AgentStatus.Stopped);
            }
        }
    }


    private void StopInput(AgentStatus status)
    {
        InputQueue.Stop();
        SetInputAvailable(false);
        UpdateRow(status);
    }


    private void RenderInterruptedTurn()
    {
        _logger.LogDebug("Assistant turn interrupted");
        SetHint(IdleHint, Display.HistoryColor.Dim);
        UpdateTranscript();
    }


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


    private void EndTurnLifecycle()
    {
        TurnState.ClearSuppression();
        TurnEnded?.Invoke();
    }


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
                {
                    SubmitCompletedSpeech(sentence, completed.FromMic);
                }
                else
                {
                    lock (_speechGate) _speechHold.Completed(completed.FromMic, SpeechClock());
                }


                UpdateTranscript();
                SetStatus("transcription: connected", Display.HistoryColor.Ok);
                break;

            case TranscriptionEvent.SpeechDetected speech:
                lock (_speechGate) _speechHold.SpeechDetected(speech.FromMic);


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
                _currentDelta = null;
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


                throw new UnreachableException(
                    $"Unhandled transcription event: {evt.GetType().Name}");
        }
    }


    internal void RenderStatus()
    {
        var micMuted = MicMute.IsMuted;
        var othersMuted = SubscribesToOthers && OthersMute.IsMuted;


        if (_micMonitor.IsClipped)
        {
            if (!_clipWarned)
            {
                _clipWarned = true;
                AppendLine(
                    "⚠ Microphone samples have repeatedly reached full scale (clipping). Lower the input volume or select another microphone.",
                    Display.HistoryColor.Warn);
            }
        }
        else
            _clipWarned = false;


        var suffix = StreamStatusSuffix(fromMic: true, micMuted);
        if (SubscribesToOthers)
            suffix += StreamStatusSuffix(fromMic: false, othersMuted);

        _display.SetStatus(Id, _statusBase + suffix, _statusColor);
    }

    private string MicLabel => SubscribesToOthers ? "me" : "mic";


    private static string MutedStatus(string label) => $"{label}: {MutedIndicator}";


    private string StreamStatusSuffix(bool fromMic, bool muted)
    {
        var label = fromMic ? MicLabel : "others";
        var monitor = fromMic ? _micMonitor : OthersMonitor;
        var body = muted
            ? $"{MutedStatus(label)} {Orchestrator.LevelMeter(monitor.Level)}"
            : $"{label}: {Orchestrator.LevelMeter(monitor.Level)}";
        return $"{Display.HistoryColor.Default.Ansi}   {body}";
    }


    internal string IdleHint => SubscribesToOthers
        ? MeetingIdleHint(MicMute.IsMuted, OthersMute.IsMuted)
        : SingleStreamIdleHint(MicMute.IsMuted);

    private static string MeetingIdleHint(bool micMuted, bool othersMuted) => (micMuted, othersMuted) switch
    {
        (false, false) => "🎤 Me · 🔊 Others — listening…",
        (true, false) => "🔇 Me muted — 🔊 Others still listening (F2 to unmute)",
        (false, true) => "🔊 Others muted — 🎤 Me still listening (F3 to unmute)",
        (true, true) => "🔇 Me and 🔊 Others muted (F2/F3 to unmute)"
    };

    private static string SingleStreamIdleHint(bool micMuted) => micMuted
        ? "🔇 Microphone muted — press F2 to unmute"
        : "🎤 Start talking…";


    private bool IsStreamMuted(bool fromMic) => fromMic ? MicMute.IsMuted : OthersMute.IsMuted;

    private string ListeningHint(bool fromMic)
    {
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


    private void UpdateRow(AgentStatus status)
    {
        _rowStatus = status;
        var others = SubscribesToOthers
            ? OthersMute.IsMuted ? OthersSubscription.Muted : OthersSubscription.Live
            : OthersSubscription.NotSubscribed;
        _display.SetAgentRow(Id, new AgentRowState(MicMute.IsMuted, others));
    }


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
        LocalLane.Dispose();
    }
}