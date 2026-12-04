namespace Sancho.Console.Orchestration;

/// <summary>
/// One agent's turn state: the consumer-only <see cref="ToolCallRun"/> and the
/// suppression signal the press sets before <see cref="Agents.AgentService.Interrupt"/>.
/// The press only flips suppression; the agent-event consumer reads it and
/// clears it on a turn boundary, so the tool run is never touched off-thread.
/// </summary>
internal sealed class TurnState
{
    private volatile bool _suppressOutput;
    private long _escalationAt = -1; // -1 = unarmed

    internal ToolCallRun ToolRun { get; } = new();

    /// <summary>True while output produced for the abandoned turn must stay hidden.</summary>
    internal bool IsSuppressed => _suppressOutput;

    internal void Suppress() => _suppressOutput = true;

    internal void ClearSuppression() => _suppressOutput = false;

    /// <summary>The pending quit arm, or -1; read and written atomically.</summary>
    internal long EscalationAt => Interlocked.Read(ref _escalationAt);

    internal void ArmQuit(long now) => Interlocked.Exchange(ref _escalationAt, now);

    internal void ClearEscalation() => Interlocked.Exchange(ref _escalationAt, -1);
}
