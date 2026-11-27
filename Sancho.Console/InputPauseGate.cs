namespace Sancho.Console;

/// <summary>
/// The shared running/paused state. Mutated only through <see cref="Toggle"/>
/// (atomic) and read lock-free from the capture and transcription hot paths.
/// </summary>
internal sealed class InputPauseGate
{
    private int _paused; // 0 = running, 1 = paused

    /// <summary>True while input processing is paused.</summary>
    public bool IsPaused => Volatile.Read(ref _paused) != 0;

    /// <summary>Flips the state atomically and returns the new paused state.</summary>
    public bool Toggle()
    {
        while (true)
        {
            var current = Volatile.Read(ref _paused);
            var next = current == 0 ? 1 : 0;
            if (Interlocked.CompareExchange(ref _paused, next, current) == current)
                return next != 0;
        }
    }
}
