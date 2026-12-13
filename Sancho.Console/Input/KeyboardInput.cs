namespace Sancho.Console.Input;

/// <summary>
/// Drives the interactive key loop: reads intercepted keys, maps them through
/// <see cref="KeyBindings"/>, filters held-key mute repeats and dispatches
/// semantic commands until the handler asks to stop. Owns the console raw mode
/// it changes.
/// </summary>
public sealed class KeyboardInput
{
    // F2 and F3 are the stream mute toggles. Auto-repeat from a held key
    // arrives faster than a deliberate second press, so repeats inside this
    // window are ignored. The window sits above the usual OS repeat delay
    // (~500 ms). Each toggle key keeps its own clock, so a held key never
    // suppresses a deliberate press of the other.
    internal const long MuteRepeatWindowMilliseconds = 700;

    private long? _lastMicMuteEventTicks;
    private long? _lastOthersMuteEventTicks;

    /// <summary>True when there is a console to read keys from (stdin is not redirected).</summary>
    public bool IsAvailable { get; }

    /// <summary>Test seam: reads one intercepted key. Production reads the console.</summary>
    internal Func<ConsoleKeyInfo> ReadKey { get; set; } = () => System.Console.ReadKey(intercept: true);

    /// <summary>Test seam: the monotonic clock used by the mute repeat window.</summary>
    internal Func<long> Clock { get; set; } = () => Environment.TickCount64;

    public KeyboardInput() : this(!System.Console.IsInputRedirected)
    {
    }

    internal KeyboardInput(bool available) => IsAvailable = available;

    /// <summary>
    /// Runs the key loop until <paramref name="dispatch"/> returns false or
    /// <paramref name="ct"/> is cancelled. The read is blocking, so the loop runs
    /// on a worker. <paramref name="dispatch"/> is the runtime port back to the
    /// run coordinator; the adapter never references it.
    /// </summary>
    public Task RunAsync(Func<InputCommand, bool> dispatch, CancellationToken ct)
    {
        // Capture and enable raw mode before the first read so a key press
        // during startup is buffered as a keystroke rather than a SIGINT.
        var restore = CaptureAndEnableRawMode();

        // ReadKey blocks and cannot observe cancellation: restoring from the
        // registration keeps the terminal usable while a read is still pending.
        var registration = ct.Register(restore);

        return Task.Run(async () =>
        {
            try
            {
                if (!IsAvailable)
                {
                    await WaitForCancellationAsync(ct);
                    return;
                }

                while (true)
                {
                    ConsoleKeyInfo key;
                    try
                    {
                        key = ReadKey();
                    }
                    catch (InvalidOperationException)
                    {
                        // stdin stopped being a console — only cancellation can end the run now.
                        await WaitForCancellationAsync(ct);
                        return;
                    }

                    var command = KeyBindings.Map(key);
                    switch (command)
                    {
                        case InputCommand.Ignore:
                            continue;
                        case InputCommand.ToggleMicMute:
                            if (IsMuteRepeat(ref _lastMicMuteEventTicks))
                                continue;
                            break;
                        case InputCommand.ToggleOthersMute:
                            if (IsMuteRepeat(ref _lastOthersMuteEventTicks))
                                continue;
                            break;
                    }

                    if (!dispatch(command))
                        return;
                }
            }
            finally
            {
                await registration.DisposeAsync();
                restore();
            }
        }, CancellationToken.None);
    }

    /// <summary>
    /// True when this toggle event, on the given key's clock, is a held-key
    /// repeat. The window slides on every event of that key, ignored or not, so
    /// a held key toggles exactly once instead of again every window-length.
    /// </summary>
    private bool IsMuteRepeat(ref long? lastEventTicks)
    {
        var now = Clock();
        var repeating = lastEventTicks is { } last
                        && now - last < MuteRepeatWindowMilliseconds;
        lastEventTicks = now;
        return repeating;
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

    /// <summary>
    /// Captures the current raw-mode setting and enables Ctrl+C-as-input when a
    /// console is available. Returns an idempotent restore action; it is a no-op
    /// when the setting could not be read or written.
    /// </summary>
    private Action CaptureAndEnableRawMode()
    {
        // Never touch the raw-mode setting without a real console: a test host
        // (or any redirected run) must keep its own stdin untouched.
        if (!IsAvailable || System.Console.IsInputRedirected)
            return () => { };

        bool? previous = null;
        try { previous = System.Console.TreatControlCAsInput; }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
        {
        }

        if (previous is not { } value)
            return () => { };

        try { System.Console.TreatControlCAsInput = true; }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
        {
            // Fall back to Ctrl+C's SIGINT path.
        }

        return () =>
        {
            try { System.Console.TreatControlCAsInput = value; }
            catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException) { }
        };
    }
}
