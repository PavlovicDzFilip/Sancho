using Microsoft.Extensions.Logging;

namespace Sancho.Console.Orchestration;

/// <summary>
/// Owns the pause state and the interactive key loop: the pause shortcut
/// toggles pause/resume, Ctrl+C returns so the orchestrator can drive
/// shutdown. Public only because it is a public-constructor dependency of the
/// public <see cref="Orchestrator"/>.
/// </summary>
public sealed class PauseController(ILogger<PauseController> logger)
{
    internal const string PauseNotice = "Input paused — nothing is being transcribed.";
    internal const string ResumeNotice = "Input resumed.";

    /// <summary>The shortcut that toggles pause; the feature itself is simply "pause".</summary>
    private const ConsoleKey PauseKey = ConsoleKey.F2;

    /// <summary>
    /// Longer than the OS maximum initial key-repeat delay, so auto-repeat
    /// events while the key is held are ignored. Trade-off: a deliberate
    /// second toggle within this window is coalesced; the user presses again.
    /// </summary>
    private const long QuietWindowMs = 1100;

    private int _paused; // 0 = running, 1 = paused
    private long _lastPressMs;
    private bool _hasSeenPress;

    /// <summary>True while input processing is paused; read from the audio path.</summary>
    internal bool IsPaused => Volatile.Read(ref _paused) != 0;

    /// <summary>Raised with the new paused state after each accepted press.</summary>
    internal Action<bool>? PausedChanged { get; set; }

    /// <summary>
    /// Reads keys until Ctrl+C (returns) or cancellation. The pause shortcut
    /// toggles pause after hold suppression; when stdin is not an interactive
    /// console the key is inert and only cancellation/SIGINT ends the wait.
    /// </summary>
    internal async Task ListenAsync(CancellationToken ct)
    {
        if (System.Console.IsInputRedirected)
        {
            await WaitForCancellationAsync(ct);
            return;
        }

        try
        {
            while (true)
            {
                var key = System.Console.ReadKey(intercept: true);
                if (key.Key == ConsoleKey.C && (key.Modifiers & ConsoleModifiers.Control) > 0)
                    return;
                if (key.Key == PauseKey && IsFreshPress(Environment.TickCount64))
                    Toggle();
            }
        }
        catch (InvalidOperationException)
        {
            // A non-interactive host can still report a console but refuse key
            // reads. Stay inert — exactly as today — so Task.WhenAny does not
            // treat a faulted key task as a shutdown.
            await WaitForCancellationAsync(ct);
        }
    }

    /// <summary>True for a fresh press, false for auto-repeat of a held key.</summary>
    private bool IsFreshPress(long nowMs)
    {
        var accepted = !_hasSeenPress || nowMs - _lastPressMs >= QuietWindowMs;
        _lastPressMs = nowMs;
        _hasSeenPress = true;
        return accepted;
    }

    private void Toggle()
    {
        var paused = ToggleState();
        logger.LogDebug("Input pause state changed to {State}", paused ? "paused" : "running");
        PausedChanged?.Invoke(paused);
    }

    private bool ToggleState()
    {
        while (true)
        {
            var current = Volatile.Read(ref _paused);
            var next = current == 0 ? 1 : 0;
            if (Interlocked.CompareExchange(ref _paused, next, current) == current)
                return next != 0;
        }
    }

    private static async Task WaitForCancellationAsync(CancellationToken ct)
    {
        try { await Task.Delay(Timeout.Infinite, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
}
