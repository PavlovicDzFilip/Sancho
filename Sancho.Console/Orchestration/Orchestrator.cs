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
    MicLevelMonitor micMonitor,
    ILogger<Orchestrator> logger,
    PauseController pauseController)
{
    // Most recent ~30 s of audio is kept in the channel: a disconnect outage
    // buffers recent speech for replay without growing memory forever.
    private const int BufferedAudioSeconds = 30;
    private const int AudioChunkMilliseconds = 100; // matches the capture sources' chunk size

    /// <summary>Status label shown while input is paused (owned here, not by the controller).</summary>
    internal const string PausedStatus = "transcription: paused";

    /// <summary>Cue shown while paused; hidden behind queued text, like any hint.</summary>
    internal const string PausedHint = "Paused — press F2 to resume";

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
    private string? _currentDelta;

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

    // Pause presentation: the live status/hint are snapshotted on pause and
    // restored on resume unless transcription failed while paused. The meter
    // is frozen at the pause level so it cannot imply active listening.
    private bool _paused;
    private double _pausedLevel;
    private string _pausedStatusSnapshot = "";
    private Display.HistoryColor _pausedStatusColor = Display.HistoryColor.Warn;
    private string? _pausedHintSnapshot;
    private Display.HistoryColor _pausedHintColor = Display.HistoryColor.Dim;
    private bool _failedWhilePaused;

    private TranscriptSink _sink = null!;

    public async Task RunAsync(CancellationToken ct)
    {
        display.Start();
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

        if (NotesMode)
        {
            var notesPath = Path.Combine(cliArgs.ResolveWorkingDirectory(),
                $"sancho-notes-{DateTime.Now:yyyy-MM-dd}.md");
            _notes = new StreamWriter(notesPath, append: true, Encoding.UTF8) { AutoFlush = true };
            display.History.AppendLine(
                $"📝 Transcribing to {Path.GetFileName(notesPath)} — the assistant is not involved.");
            display.History.AppendLine("   Speak naturally. Press F2 to pause, CTRL + C to stop.");
        }
        else
        {
            display.History.AppendLine("🎤 Live transcription + assistant started.");
            display.History.AppendLine("   Flags: --continue / -c   pick a previous session to resume");
            display.History.AppendLine("   Speak naturally. Press F2 to pause, CTRL + C to stop.");
        }

        // Route finalized transcripts without a pause branch: gating happens
        // before a transcript exists, so a flushed pre-pause utterance is
        // delivered normally and paused audio never reaches this sink.
        _sink = new TranscriptSink(NotesMode ? AppendNote : null, _inputQueue);

        if (MeetingMode)
            display.History.AppendLine("🔊 Meeting mode — mic + system output, lines labeled Me/Others.");

        if (agentService is { ContinueSession: true })
            PrintContinuedSession();

        // Render the transcript panel immediately so the task area is visible on startup.
        display.Transcript.Clear();
        SetStatus("transcription: connecting…", Display.HistoryColor.Warn);

        SetHint("🎤 Start talking…", Display.HistoryColor.Dim);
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
        // The writers are pause-gated: paused chunks never enter the pipeline.
        var micWriter = new PauseGatedWriter(channel.Writer, pauseController.Gate);
        var captureTask = audioSource.CaptureAsync(micWriter, captureCts.Token);
        var loopbackTask = loopback is null
            ? null
            : loopback.CaptureAsync(
                new PauseGatedWriter(loopbackChannel!.Writer, pauseController.Gate), captureCts.Token);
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

        void OnCancelKeyPress(object? sender, System.ConsoleCancelEventArgs e)
        {
            // Unix delivers Ctrl+C as SIGINT rather than a ReadKey keystroke;
            // cancel the run and let the graceful shutdown finalize the file.
            e.Cancel = true;
            cts.Cancel();
        }

        System.Console.CancelKeyPress += OnCancelKeyPress;
        pauseController.PausedChanged += OnPausedChanged;
        try
        {
            // Windows delivers Ctrl+C as a ReadKey keystroke; Unix delivers it
            // as SIGINT (CancelKeyPress). Either path cancels the run; F2 is
            // handled inside the controller after hold suppression.
            var keyTask = Task.Run(() => pauseController.ListenAsync(cts.Token));

            var cancelTask = Task.Delay(Timeout.Infinite, cts.Token);
            await Task.WhenAny(keyTask, cancelTask);

            await cts.CancelAsync();
            var shutdownTasks = new List<Task> { captureTask, transcribeTask, micTask };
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
            pauseController.PausedChanged -= OnPausedChanged;
            _notes?.Dispose();
        }

        display.History.AppendLine("✅ Done.");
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

    // ── Agent event consumer ───────────────────────────────────────

    private async Task ConsumeAgentEventsAsync(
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
                        _inputQueue.MarkReady();
                        TryFlushBuffer();
                        break;

                    case AgentEvent.TurnStart:
                        display.History.AppendLine("🤖", Display.HistoryColor.Claude);
                        break;

                    case AgentEvent.AssistantText(var text):
                        display.History.AppendLine(text, color: Display.HistoryColor.Claude);
                        break;

                    case AgentEvent.ToolUse(var name, var preview):
                        display.History.AppendLine($"🔧 {name}: {preview}", Display.HistoryColor.Dim);
                        break;

                    case AgentEvent.ToolResult(var toolId, var isError):
                        display.History.AppendLine(
                            $"tool {toolId}… {(isError ? "✗" : "✓")}",
                            color: Display.HistoryColor.Dim);
                        break;

                    case AgentEvent.TurnComplete:
                        break;

                    case AgentEvent.Status(var msg, _) when msg.StartsWith(
                        "[claude-code:unrecognized_model]", StringComparison.Ordinal):
                        // Claude Code's model-registry warning when a third-party backend
                        // model id (e.g. DeepSeek) is configured — benign, keep it out of
                        // the transcript but still available at Debug verbosity.
                        logger.LogDebug("Ignored agent stderr diagnostic: {Msg}", msg);
                        break;

                    case AgentEvent.Status(var msg, _):
                        display.History.AppendLine(msg, Display.HistoryColor.Dim);
                        break;

                    case AgentEvent.Error(var msg):
                        logger.LogError("Agent error: {Msg}", msg);
                        display.History.AppendLine($"⚠ {msg}");
                        break;
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            _inputQueue.Stop();
            if (!ct.IsCancellationRequested)
            {
                display.History.AppendLine("🛑 Assistant stopped — restart Sancho to resume.", Display.HistoryColor.Error);
                UpdateTranscript();
                lifetime.Cancel();
            }
        }
    }

    // ── Transcription loop ─────────────────────────────────────────

    private async Task RunTranscriptionLoopAsync(
        IAsyncEnumerable<byte[]> audioInput, CancellationTokenSource captureCts, CancellationToken ct)
        => await ConsumeTranscriptionEvents(
            transcriptionService.TranscribeAsync(audioInput, ct, () => pauseController.IsPaused),
            captureCts, ct);

    /// <summary>Meeting mode: two sources, tagged events, same consumer.</summary>
    private async Task RunMeetingTranscriptionLoopAsync(
        IAsyncEnumerable<byte[]> micInput,
        IAsyncEnumerable<byte[]> loopbackInput,
        CancellationTokenSource captureCts,
        CancellationToken ct)
        => await ConsumeTranscriptionEvents(
            transcriptionService.TranscribeMeetingAsync(
                micInput, loopbackInput, ct, () => pauseController.IsPaused),
            captureCts, ct);

    private async Task ConsumeTranscriptionEvents(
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
                    SetHint("🎤 Start talking…", Display.HistoryColor.Dim);
                    var sentence = completed.Transcript.Trim();
                    if (!string.IsNullOrWhiteSpace(sentence))
                    {
                        if (MeetingMode)
                            sentence = (completed.FromMic ? "Me: " : "Others: ") + sentence;

                        _sink.Deliver(sentence);
                        if (!NotesMode)
                            TryFlushBuffer();
                    }

                    UpdateTranscript();
                    SetStatus("transcription: connected", Display.HistoryColor.Ok);
                    break;

                case TranscriptionEvent.SpeechDetected:
                    // Activity lives in the hint line — the status label only
                    // ever shows the connection state (connected/reconnecting/
                    // failed), so it stays untouched here.
                    SetHint("🎤 Listening — I'll transcribe when you pause", Display.HistoryColor.Ok);
                    UpdateTranscript();
                    break;

                case TranscriptionEvent.Decoding:
                    SetHint("⏳ Transcribing…", Display.HistoryColor.Ok);
                    UpdateTranscript();
                    break;

                case TranscriptionEvent.Connected:
                    SetStatus("transcription: connected", Display.HistoryColor.Ok);
                    SetHint("🎤 Start talking…", Display.HistoryColor.Dim);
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
                    // Restoring the pre-pause status on resume must not mask a
                    // fatal failure that happened while paused.
                    if (_paused)
                        _failedWhilePaused = true;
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
    }

    /// <summary>
    /// Handles an accepted F2 toggle on the key thread: snapshots or restores
    /// the live status/hint, appends one history line, and redraws both panels
    /// synchronously so the paused state appears well within 200 ms.
    /// </summary>
    private void OnPausedChanged(bool paused)
    {
        if (paused)
        {
            _pausedStatusSnapshot = _statusBase;
            _pausedStatusColor = _statusColor;
            _pausedHintSnapshot = _hintText;
            _pausedHintColor = _hintColor;
            _pausedLevel = micMonitor.Level;
            _failedWhilePaused = false;
            _paused = true;
            display.History.AppendLine(PauseController.PauseNotice, Display.HistoryColor.Warn);
        }
        else
        {
            _paused = false;
            if (!_failedWhilePaused)
            {
                _statusBase = _pausedStatusSnapshot;
                _statusColor = _pausedStatusColor;
                _hintText = _pausedHintSnapshot;
                _hintColor = _pausedHintColor;
            }

            display.History.AppendLine(PauseController.ResumeNotice, Display.HistoryColor.Ok);
        }

        RenderStatus();
        UpdateTranscript();
    }

    /// <summary>Redraws the status bar: transcription state + live mic level.</summary>
    private void RenderStatus()
    {
        if (_paused)
        {
            // Frozen meter and no clipping logic: the paused display must not
            // imply active listening or react to the (still-running) capture.
            var frozen = $"{Display.HistoryColor.Default.Ansi}   mic: {LevelMeter(_pausedLevel)}";
            display.Transcript.SetStatus(PausedStatus + frozen, Display.HistoryColor.Warn);
            return;
        }

        var clipped = micMonitor.IsClipped;

        // No "no signal" text: silence shows as a flat meter; clipping
        // warns once in the history above.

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

        // "mic:" and the meter color themselves (default/white, so the mic
        // reads as normal text); the outer color applies to the connection
        // label only, so it never changes with signal state.
        var suffix = $"{Display.HistoryColor.Default.Ansi}   mic: {LevelMeter(micMonitor.Level)}";
        display.Transcript.SetStatus(_statusBase + suffix, _statusColor);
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
        var snapshot = _inputQueue.Snapshot();
        // While paused the cue is substituted (and, like any hint, sits behind
        // queued text); the status line above still shows the paused state.
        var hint = _paused ? PausedHint : _hintText;
        var hintColor = _paused ? Display.HistoryColor.Warn : _hintColor;
        display.Transcript.Set(snapshot, _currentDelta, hint, hintColor);
    }

    // ── Buffer flush ───────────────────────────────────────────────

    private void TryFlushBuffer()
    {
        try
        {
            var combined = _inputQueue.TrySend(agentService!.Send);
            if (combined is null) return;
            foreach (var line in combined.Split(Environment.NewLine))
                display.History.AppendLine($"💬 {line}");
            UpdateTranscript();
        }
        catch (InvalidOperationException ex)
        {
            logger.LogError(ex, "Assistant rejected buffered speech");
            display.History.AppendLine($"⚠ Assistant could not accept speech: {ex.Message}", Display.HistoryColor.Error);
            UpdateTranscript();
        }
    }
}
