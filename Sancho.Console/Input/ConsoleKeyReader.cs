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
    /// for the run token and only then completes. A handler error is reported
    /// through <paramref name="onError"/>; a transient error keeps the loop
    /// listening, while an unusable input/console path stops reading and waits
    /// for shutdown — the task itself never faults.
    /// </summary>
    public Task RunAsync(
        Func<ConsoleKeyInfo, bool> onKey,
        CancellationToken ct,
        Action<Exception>? onError = null)
    {
        if (!_isInteractive)
            return WaitForCancellationAsync(ct);

        return Task.Run(async () =>
        {
            while (true)
            {
                ConsoleKeyInfo key;
                try
                {
                    key = _readKey();
                }
                catch (InvalidOperationException)
                {
                    // stdin went away (closed/redirected mid-run): keep the run alive
                    // so only SIGINT/Ctrl+C can end it.
                    await WaitForCancellationAsync(ct);
                    return;
                }

                try
                {
                    if (!onKey(key))
                        return;
                }
                catch (OperationCanceledException)
                {
                    return;
                }
                catch (Exception ex) when (ex is InvalidOperationException or IOException or ObjectDisposedException)
                {
                    // The input/console path itself is unusable: report it, stop
                    // reading, and keep the run alive until shutdown.
                    onError?.Invoke(ex);
                    await WaitForCancellationAsync(ct);
                    return;
                }
                catch (Exception ex)
                {
                    // A rendering/submission error must not end a healthy run:
                    // report it and keep listening for the next key.
                    onError?.Invoke(ex);
                }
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
