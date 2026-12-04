using System.Diagnostics;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Sancho.Console.LocalCommands;
using Sancho.Console.Transcription;

namespace Sancho.Console.Orchestration;

/// <summary>
/// Owns the run: capture setup, the transcription/typed routing, the shared
/// interrupt/quit arm and shutdown. The one implicit agent's state lives in
/// <see cref="AgentWorkspace"/>; this type owns no per-agent state.
/// </summary>
public sealed class Orchestrator(
    AudioSourceFactory audioSourceFactory,
    LocalTranscriptionService transcriptionService,
    CliArgs cliArgs,
    AgentService? agentService,
    Display display,
    AudioLevelMonitor micMonitor,
    ILocalCommandRunner commandRunner,
    ILogger<Orchestrator> logger,
    ILoggerFactory loggerFactory)
{
    // Most recent ~30 s of audio is kept in the channel: a disconnect outage
    // buffers recent speech for replay without growing memory forever.
    private const int BufferedAudioSeconds = 30;
    private const int AudioChunkMilliseconds = 100; // matches the capture sources' chunk size

    private readonly AgentWorkspace _workspace = new(
        display.SelectedAgentId,
        agentService,
        cliArgs,
        display,
        micMonitor,
        commandRunner,
        loggerFactory.CreateLogger<AgentWorkspace>(),
        loggerFactory.CreateLogger<LocalLane>());

    // Owns the interactive key loop and the raw-mode setting it changes.
    private readonly KeyboardInput _keyboard = new();

    // Test seam for the interrupt escalation window; the key reader has its own clock.
    internal Func<long> Clock { get; set; } = () => Environment.TickCount64;

    // F3 interrupt: one Ctrl+C abandons the in-flight turn; a second press
    // within the quit window quits only while that same turn is still
    // unresolved (or an idle quit is armed). Every turn lifecycle event clears
    // the arm, so interrupting two different turns is two first presses.
    internal const long QuitWindowMilliseconds = 2000;

    /// <summary>True when <c>--meeting</c> was passed: mic + system output.</summary>
    private bool MeetingMode => cliArgs.Meeting;

    /// <summary>The system-output stream's level tracker (test seam; no rendering side effects).</summary>
    internal AudioLevelMonitor OthersMonitor => _workspace.OthersMonitor;

    /// <summary>The microphone mute for this run (test seam; no rendering side effects).</summary>
    internal StreamMute MicMute => _workspace.MicMute;

    /// <summary>The Others-stream mute for this run (test seam; no rendering side effects).</summary>
    internal StreamMute OthersMute => _workspace.OthersMute;

    /// <summary>The pending-speech queue (test seam; not production API).</summary>
    internal AgentInputQueue InputQueue => _workspace.InputQueue;

    /// <summary>The one implicit workspace (test seam; not production API).</summary>
    internal AgentWorkspace Workspace => _workspace;

    /// <summary>
    /// Creates this run's capture sources: always the microphone, plus the
    /// system-output loopback with its own mute in meeting mode. A loopback
    /// creation failure disposes the already-built mic so a missing loopback
    /// never leaves a running microphone behind. The platform builders stay
    /// private; this is the seam a device-free test drives.
    /// </summary>
    internal (IAudioSource Mic, IAudioSource? Others) CreateAudioSources()
    {
        var mic = audioSourceFactory.Create(_workspace.MicMute);
        if (!MeetingMode)
            return (mic, null);

        try
        {
            return (mic, audioSourceFactory.CreateLoopback(_workspace.OthersMute));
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
        _workspace.SetInputAvailable(_keyboard.IsAvailable);
        display.Start(WorkspaceHelp.Compose(cliArgs, _keyboard.IsAvailable));

        // Control hints live in the help panel now; the banner keeps only
        // mode-specific content.
        if (_workspace.NotesMode)
        {
            _workspace.OpenNotes();
        }
        else
        {
            _workspace.AppendLine("🎤 Live transcription + assistant started.");
        }

        if (MeetingMode)
            _workspace.AppendLine("🎤 Me + 🔊 Others — meeting mode, lines labeled Me/Others.");

        if (_workspace.Agent is { ContinueSession: true })
            _workspace.PrintContinuedSession();

        // Render the transcript panel immediately so the task area is visible on startup.
        _workspace.ClearTranscript();
        _workspace.SetStatus("transcription: connecting…", Display.HistoryColor.Warn);

        _workspace.SetHint(_workspace.IdleHint, Display.HistoryColor.Dim);
        _workspace.UpdateTranscript();

        // The ALSA mixer knows for certain whether the mic-mute switch is on
        // (the physical button toggles the Capture switch) — warn once at
        // startup; the status bar tracks the live signal from here on.
        var mutedCards = AlsaMixerCheck.FindMutedCaptureControls(logger);
        if (mutedCards.Count > 0)
        {
            var cardHint = mutedCards[0].Replace("card ", "-c ");
            _workspace.AppendLine(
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
                new LevelTrackedWriter(loopbackChannel!.Writer, _workspace.OthersMonitor), captureCts.Token);
        var agentEvents = _workspace.Agent?.RunAsync(cts.Token);
        var agentTask = agentEvents is null ? null : _workspace.ConsumeAgentEventsAsync(agentEvents, cts);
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
            _workspace.LocalLane.Stop();
            await cts.CancelAsync();
            _workspace.LocalLane.Complete();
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
            _workspace.Dispose();
        }

        display.Complete();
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
                _workspace.ToggleMicMute();
                return true;

            case InputCommand.ToggleOthersMute:
                _workspace.ToggleOthersMute();
                return true;

            case InputCommand.InterruptOrQuit:
                var now = Clock();
                var armedAt = _workspace.TurnState.EscalationAt;
                if (armedAt >= 0 && now - armedAt < QuitWindowMilliseconds)
                {
                    // Feedback belongs in the chat pane: the workspace owns the
                    // alternate screen, so a logger Information line would print
                    // outside the layout.
                    _workspace.AppendLine("⏹ Stopping Sancho…", Display.HistoryColor.Dim);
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
                _workspace.CommitTypedDraft();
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
    /// One Ctrl+C press: abandon the agent's in-flight turn, or arm the idle
    /// quit when there is none. The arm is recorded before
    /// <see cref="AgentService.Interrupt"/> so a terminal event processed during
    /// the call cannot be overwritten by a stale arm.
    /// </summary>
    private void HandleInterruptRequest(long now)
    {
        _workspace.TurnState.ArmQuit(now);
        _workspace.TurnState.Suppress();

        if (_workspace.Agent?.Interrupt() == true)
        {
            // The press owns this line. Waiting for TurnInterrupted alone can
            // leave no feedback when a cancellation backend resolves the turn
            // as TurnComplete or shutdown drops the acknowledgement; not
            // rendering it on the event keeps the line exactly once.
            _workspace.AppendLine("⏹ Interrupted", Display.HistoryColor.Dim);
            logger.LogDebug("Interrupted the in-flight assistant turn.");
            return;
        }

        // Nothing was in flight: keep the run alive and arm the double press.
        _workspace.TurnState.ClearSuppression();
        _workspace.AppendLine(
            "⏹ Nothing to interrupt — press Ctrl+C again to quit", Display.HistoryColor.Dim);
        logger.LogDebug("Ctrl+C with no in-flight turn: quit armed.");
    }

    // ── Workspace seams (P0 delegates to the one implicit workspace) ──

    /// <summary>Classifies and routes the input row's draft (workspace seam).</summary>
    internal void CommitTypedDraft() => _workspace.CommitTypedDraft();

    /// <summary>The shared speech/typed delivery funnel (workspace seam).</summary>
    internal bool SubmitUtterance(string text, bool fromMic)
        => _workspace.SubmitUtterance(text, fromMic);

    /// <summary>Sends the pending batch on the backend's Ready (workspace seam).</summary>
    internal void TryFlushBuffer() => _workspace.TryFlushBuffer();

    /// <summary>Consumes one backend's event stream into this agent's state (workspace seam).</summary>
    internal Task ConsumeAgentEventsAsync(
        IAsyncEnumerable<AgentEvent> events, CancellationTokenSource lifetime)
        => _workspace.ConsumeAgentEventsAsync(events, lifetime);

    /// <summary>Consumes transcription events into this agent's state (workspace seam).</summary>
    internal Task ConsumeTranscriptionEvents(
        IAsyncEnumerable<TranscriptionEvent> events,
        CancellationTokenSource captureCts,
        CancellationToken ct)
        => _workspace.ConsumeTranscriptionEvents(events, captureCts, ct);

    /// <summary>Runs the serial local-command lane for this agent (workspace seam).</summary>
    internal Task ConsumeLocalCommandsAsync(CancellationToken ct) => _workspace.LocalLane.RunAsync(ct);

    /// <summary>Redraws the status bar from this agent's state (workspace seam).</summary>
    internal void RenderStatus() => _workspace.RenderStatus();

    /// <summary>Prints the resumed session's prior messages in order (workspace seam).</summary>
    internal void PrintContinuedSession() => _workspace.PrintContinuedSession();

    // ── Transcription loop ─────────────────────────────────────────

    private async Task RunTranscriptionLoopAsync(
        IAsyncEnumerable<byte[]> audioInput, CancellationTokenSource captureCts, CancellationToken ct)
        => await _workspace.ConsumeTranscriptionEvents(
            transcriptionService.TranscribeAsync(audioInput, ct), captureCts, ct);

    /// <summary>Meeting mode: two sources, tagged events, same consumer.</summary>
    private async Task RunMeetingTranscriptionLoopAsync(
        IAsyncEnumerable<byte[]> micInput,
        IAsyncEnumerable<byte[]> loopbackInput,
        CancellationTokenSource captureCts,
        CancellationToken ct)
        => await _workspace.ConsumeTranscriptionEvents(
            transcriptionService.TranscribeMeetingAsync(micInput, loopbackInput, ct), captureCts, ct);

    /// <summary>Re-renders the status bar at 10 Hz so the mic meter feels live and signal loss appears without any event.</summary>
    private async Task MonitorMicAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                _workspace.RenderStatus();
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

    /// <summary>
    /// Maps a stream identity to its transcript colour. Meeting mode gives each
    /// speaker a stable colour; every other mode renders plain. The display
    /// itself drops colour when stdout is redirected.
    /// </summary>
    internal static Display.HistoryColor? SpeakerColor(bool fromMic, bool meeting)
        => meeting
            ? (fromMic ? Display.HistoryColor.Me : Display.HistoryColor.Others)
            : null;
}
