namespace Sancho.Console.Orchestration;

/// <summary>
/// Decides whether an F2 key event is a fresh press or auto-repeat. It is
/// time-based rather than using <see cref="System.Console.KeyAvailable"/>: a
/// press is accepted only when at least <see cref="QuietWindowMs"/> has elapsed
/// since the previous F2 event, and every event refreshes that timestamp. A
/// held key therefore keeps the window closed for the whole hold, while a
/// release followed by a fresh press after the window toggles again.
/// </summary>
internal sealed class HoldSuppressor
{
    /// <summary>
    /// Longer than the OS maximum initial key-repeat delay, so auto-repeat
    /// events inside the window are rejected. Trade-off: a deliberate second
    /// toggle within this window is coalesced; the user presses again.
    /// </summary>
    public const long QuietWindowMs = 1100;

    private long _lastF2Ms;
    private bool _hasSeenF2;

    /// <summary>Returns true for a fresh press and false for auto-repeat.</summary>
    public bool OnF2(long nowMs)
    {
        var accepted = !_hasSeenF2 || nowMs - _lastF2Ms >= QuietWindowMs;
        _lastF2Ms = nowMs;
        _hasSeenF2 = true;
        return accepted;
    }
}
