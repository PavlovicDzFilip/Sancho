namespace Sancho.Console.Input;

public sealed class KeyboardInput
{
    internal const long MuteRepeatWindowMilliseconds = 700;

    private long? _lastMicMuteEventTicks;
    private long? _lastOthersMuteEventTicks;


    public bool IsAvailable { get; }


    internal Func<ConsoleKeyInfo> ReadKey { get; set; } = () => System.Console.ReadKey(intercept: true);


    internal Func<long> Clock { get; set; } = () => Environment.TickCount64;

    public KeyboardInput() : this(!System.Console.IsInputRedirected)
    {
    }

    internal KeyboardInput(bool available) => IsAvailable = available;


    public Task RunAsync(Func<InputCommand, bool> dispatch, CancellationToken ct)
    {
        var restore = CaptureAndEnableRawMode();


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


    private Action CaptureAndEnableRawMode()
    {
        if (!IsAvailable || System.Console.IsInputRedirected)
            return () => { };

        bool? previous = null;
        try
        {
            previous = System.Console.TreatControlCAsInput;
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
        {
        }

        if (previous is not { } value)
            return () => { };

        try
        {
            System.Console.TreatControlCAsInput = true;
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
        {
        }

        return () =>
        {
            try
            {
                System.Console.TreatControlCAsInput = value;
            }
            catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
            {
            }
        };
    }
}