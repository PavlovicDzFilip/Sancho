using Microsoft.Extensions.Logging;

namespace Sancho.Console.Orchestration;

/// <summary>
/// Owns the pause state and the interactive key loop: F2 toggles pause/resume,
/// Ctrl+C returns so the orchestrator can drive shutdown. Public only because
/// it is a public-constructor dependency of the public <see cref="Orchestrator"/>;
/// the gate it owns stays internal and is reached through <see cref="Gate"/>.
/// </summary>
public sealed class PauseController(ILogger<PauseController> logger)
{
    internal const string PauseNotice = "Input paused — nothing is being transcribed.";
    internal const string ResumeNotice = "Input resumed.";

    private readonly InputPauseGate _gate = new();
    private readonly HoldSuppressor _suppressor = new();

    /// <summary>The shared state read by the capture and transcription hot paths.</summary>
    internal InputPauseGate Gate => _gate;

    internal bool IsPaused => _gate.IsPaused;

    /// <summary>Raised with the new paused state after each accepted F2 press.</summary>
    internal Action<bool>? PausedChanged { get; set; }

    /// <summary>
    /// Reads keys until Ctrl+C (returns) or cancellation. F2 toggles pause after
    /// hold suppression; when stdin is not an interactive console the key is
    /// inert and only cancellation/SIGINT ends the wait.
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
                if (key.Key == ConsoleKey.F2 && _suppressor.OnF2(Environment.TickCount64))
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

    private void Toggle()
    {
        var paused = _gate.Toggle();
        logger.LogInformation("{Notice}", paused ? PauseNotice : ResumeNotice);
        logger.LogDebug("Input pause state changed to {State}", paused ? "paused" : "running");
        PausedChanged?.Invoke(paused);
    }

    private static async Task WaitForCancellationAsync(CancellationToken ct)
    {
        try { await Task.Delay(Timeout.Infinite, ct); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
    }
}
