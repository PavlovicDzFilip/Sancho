using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Sancho.Console.Transcription;

namespace Sancho.Console.Orchestration;

public sealed class Orchestrator(
    AudioSourceFactory audioSourceFactory,
    LocalTranscriptionService transcriptionService,
    CliArgs cliArgs,
    AgentService? agentService,
    Display display,
    MicLevelMonitor micMonitor,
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

    private NotesFile? _notes;

    private readonly AgentInputQueue _inputQueue = new();
    private readonly TypedInputController _typedInput = new();
    private readonly ConsoleKeyReader _keyReader = ConsoleKeyReader.Default;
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

        string? notesFileName = null;
        if (NotesMode)
        {
            var notesPath = Path.Combine(cliArgs.ResolveWorkingDirectory(),
                $"sancho-notes-{DateTime.Now:yyyy-MM-dd}.md");
            OpenNotes(notesPath);
            notesFileName = Path.GetFileName(notesPath);
        }

        foreach (var line in StartupText.For(NotesMode, MeetingMode, notesFileName))
            display.History.AppendLine(line);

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
        var captureTask = audioSource.CaptureAsync(channel.Writer, captureCts.Token);
        var loopbackTask = loopback is null
            ? null
            : loopback.CaptureAsync(loopbackChannel!.Writer, captureCts.Token);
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
        try
        {
            // Windows delivers Ctrl+C as a ReadKey keystroke; Unix delivers it
            // as SIGINT (CancelKeyPress). Either path cancels the run. The
            // reader returns its task immediately, so the blocked console read
            // never delays startup or Unix shutdown. An input-path error is
            // reported and must not silently end a healthy run.
            var keyTask = _keyReader.RunAsync(OnKey, cts.Token,
                ex => logger.LogWarning(ex, "Typed input failed; typed input may be unavailable"));

            var cancelTask = Task.Delay(Timeout.Infinite, cts.Token);
            await Task.WhenAny(keyTask, cancelTask);

            // Observe a faulted input task so no exception goes unobserved;
            // the reader normally completes or waits for cancellation cleanly.
            if (keyTask.IsFaulted)
                logger.LogError(keyTask.Exception, "Typed input loop failed");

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
            _notes?.Dispose();
        }

        display.History.AppendLine("✅ Done.");
    }

    /// <summary>
    /// Applies one keystroke: edits the draft, commits it like a spoken
    /// utterance, or returns <c>false</c> on Ctrl+C to stop reading.
    /// </summary>
    private bool OnKey(ConsoleKeyInfo key)
    {
        var outcome = _typedInput.Feed(key, out var committed);
        switch (outcome)
        {
            case TypedKeyOutcome.Quit:
                return false;
            case TypedKeyOutcome.Committed:
                Submit(committed!, Speaker.Me);
                UpdateTranscript();
                break;
            case TypedKeyOutcome.Edited:
                UpdateTranscript();
                break;
            // Ignored: nothing changed, no repaint needed.
        }

        return true;
    }

    /// <summary>
    /// Opens (or replaces) the notes file and returns it, so notes routing can
    /// be exercised without starting a run.
    /// </summary>
    internal NotesFile OpenNotes(string path)
    {
        _notes = new NotesFile(path);
        return _notes;
    }

    /// <summary>
    /// Delivers text through the same path speech uses: notes file in
    /// <c>--notes</c> mode, otherwise the pending-utterance queue.
    /// </summary>
    internal void Submit(string text, Speaker speaker)
    {
        var line = AttributeLine(text, speaker, MeetingMode);
        if (NotesMode)
        {
            AppendNote(line);
            return;
        }

        _inputQueue.Add(line, speaker);
        TryFlushBuffer();
    }

    /// <summary>Prefixes a meeting-mode line with its speaker; unchanged otherwise.</summary>
    internal static string AttributeLine(string text, Speaker speaker, bool meetingMode) =>
        meetingMode ? (speaker == Speaker.Me ? "Me: " : "Others: ") + text : text;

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
                display.History.AppendLine($"💬 {text}", Display.HistoryColor.User);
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
            transcriptionService.TranscribeAsync(audioInput, ct), captureCts, ct);

    /// <summary>Meeting mode: two sources, tagged events, same consumer.</summary>
    private async Task RunMeetingTranscriptionLoopAsync(
        IAsyncEnumerable<byte[]> micInput,
        IAsyncEnumerable<byte[]> loopbackInput,
        CancellationTokenSource captureCts,
        CancellationToken ct)
        => await ConsumeTranscriptionEvents(
            transcriptionService.TranscribeMeetingAsync(micInput, loopbackInput, ct), captureCts, ct);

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
                        Submit(sentence, completed.SpokenBy);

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
            _notes!.Append(text);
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

    /// <summary>Redraws the status bar: transcription state + live mic level.</summary>
    private void RenderStatus()
    {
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
        var snapshot = _inputQueue.Snapshot()
            .Select(u => new Display.TranscriptPanel.Line(u.Text, ColorFor(u.Speaker)))
            .ToArray();
        var delta = _currentDelta is null
            ? (Display.TranscriptPanel.Line?)null
            : new Display.TranscriptPanel.Line(_currentDelta, Display.HistoryColor.User);
        var draftText = _typedInput.Draft;
        var draft = draftText.Length == 0
            ? (Display.TranscriptPanel.Line?)null
            : new Display.TranscriptPanel.Line(draftText, Display.HistoryColor.User);
        display.Transcript.Set(snapshot, delta, _hintText, _hintColor, draft);
    }

    /// <summary>Maps the speaker carried by the transcription source to its display colour.</summary>
    internal static Display.HistoryColor ColorFor(Speaker speaker) =>
        speaker == Speaker.Me ? Display.HistoryColor.User : Display.HistoryColor.Others;

    // ── Buffer flush ───────────────────────────────────────────────

    private void TryFlushBuffer()
    {
        try
        {
            var batch = _inputQueue.TrySend(agentService!.Send);
            if (batch is null) return;
            foreach (var utterance in batch)
                display.History.AppendLine($"💬 {utterance.Text}", ColorFor(utterance.Speaker));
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
