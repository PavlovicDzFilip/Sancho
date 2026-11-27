namespace Sancho.Console.Input;

/// <summary>
/// Reads console keys on a background thread and forwards them to a handler.
/// <see cref="System.Console.ReadKey"/> and
/// <see cref="System.Console.IsInputRedirected"/> are confined here; tests
/// inject both so the redirect and failure paths never need a TTY.
/// </summary>
public sealed class ConsoleKeyReader
{
    private readonly Func<ConsoleKeyInfo> _readKey;
    private readonly bool _isInteractive;

    public ConsoleKeyReader(Func<ConsoleKeyInfo> readKey, bool isInteractive)
    {
        _readKey = readKey;
        _isInteractive = isInteractive;
    }

    /// <summary>The real console: blocking reads, degraded when stdin is redirected.</summary>
    public static ConsoleKeyReader Default { get; } = new(
        () => System.Console.ReadKey(intercept: true),
        !System.Console.IsInputRedirected);

    /// <summary>
    /// Starts the read loop and returns its task immediately — never blocks the
    /// caller. The handler returns <c>false</c> to stop reading (e.g. Ctrl+C).
    /// When stdin is not interactive, or a read fails, the task instead waits
    /// for the run token and only then completes.
    /// </summary>
    public Task RunAsync(Func<ConsoleKeyInfo, bool> onKey, CancellationToken ct)
    {
        if (!_isInteractive)
            return WaitForCancellationAsync(ct);

        return Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    if (!onKey(_readKey()))
                        return;
                }
            }
            catch (InvalidOperationException)
            {
                // stdin went away (closed/redirected mid-run): keep the run alive
                // so only SIGINT/Ctrl+C can end it.
                await WaitForCancellationAsync(ct);
            }
        });
    }

    private static async Task WaitForCancellationAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(Timeout.Infinite, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
    }
}
