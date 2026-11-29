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
    private readonly AudioLevelMonitor _othersMonitor = new();
    private string? _currentDelta;

    // One process-wide mute owned by this run. It gates microphone audio at the
    // capture call site and drives the key toggle and status rendering.
    private readonly MicrophoneMute _mute = new();

    // Test seam for the auto-repeat window; the real key reader uses the clock.
    internal Func<long> Clock { get; set; } = () => Environment.TickCount64;
    private long? _lastMuteKeyTicks;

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
            display.History.AppendLine("   Speak naturally. Press CTRL + C to stop.");
        }
        else
        {
            display.History.AppendLine("🎤 Live transcription + assistant started.");
            display.History.AppendLine("   Flags: --continue / -c   pick a previous session to resume");
            display.History.AppendLine("   Speak naturally. Press CTRL + C to stop.");
        }

        if (MeetingMode)
            display.History.AppendLine("🎤 Me + 🔊 Others — meeting mode, lines labeled Me/Others.");

        // The gesture is only usable with a console to read keys from; a
        // redirected run has no mute and should not advertise one.
        if (!System.Console.IsInputRedirected)
            display.History.AppendLine("   Press F2 to mute or unmute the microphone.", Display.HistoryColor.Dim);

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
            // as SIGINT (CancelKeyPress). Either path cancels the run.
            var keyTask = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var key = System.Console.ReadKey(intercept: true);
                        if (!HandleKey(key))
                            return;
                    }
                }
                catch (InvalidOperationException)
                {
                    // stdin is redirected (no console) — only SIGINT can end the run now.
                    try { await Task.Delay(Timeout.Infinite, cts.Token); }
                    catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
                }
            });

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

    // ── Key handling ──────────────────────────────────────────────

    /// <summary>
    /// Handles one intercepted key. Returns false when the run should stop
    /// (Ctrl+C). F2 toggles mute unless it is a held-key repeat; every other
    /// key is ignored so typed input can be added without a collision.
    /// </summary>
    internal bool HandleKey(ConsoleKeyInfo key)
    {
        if (key.Key == ConsoleKey.C && (key.Modifiers & ConsoleModifiers.Control) > 0)
            return false;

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
        }

        return true;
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
                    {
                        if (MeetingMode)
                            sentence = (completed.FromMic ? "Me: " : "Others: ") + sentence;

                        if (NotesMode)
                            AppendNote(sentence);
                        else
                        {
                            _inputQueue.Add(sentence, completed.FromMic);
                            TryFlushBuffer();
                        }
                    }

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
        var suffix = MicStatusSuffix(muted);
        if (MeetingMode)
            suffix += $"   others: {LevelMeter(_othersMonitor.Level)}";
        display.Transcript.SetStatus(_statusBase + suffix, _statusColor);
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
            // output is a real console; redirected history stays colour-free.
            var colorize = MeetingMode && !Display.IsOutputRedirected;
            foreach (var line in batch)
                display.History.AppendLine(
                    $"💬 {line.Text}",
                    SpeakerColor(line.FromMic, colorize));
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
