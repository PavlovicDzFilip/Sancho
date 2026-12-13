namespace Sancho.Tests;

/// <summary>Time in milliseconds controlled by the test and observed by Sancho.</summary>
internal sealed class ManualClock(long initial = 0)
{
    private long _now = initial;
    internal long Now
    {
        get => Interlocked.Read(ref _now);
        set => Interlocked.Exchange(ref _now, value);
    }

    internal long Read() => Now;
}
