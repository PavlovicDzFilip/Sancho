namespace Sancho.Console.Orchestration;

/// <summary>
/// One agent's turn state: the consumer-only <see cref="ToolCallRun"/> and the
/// suppression signal the press sets before <see cref="Agents.AgentService.Interrupt"/>.
/// The press only flips suppression; the agent-event consumer reads it and
/// clears it on a turn boundary, so the tool run is never touched off-thread.
/// The key loop and the SIGINT handler can press concurrently, so the flag is
/// interlocked rather than volatile.
/// </summary>
internal sealed class TurnState
{
    private int _suppressOutput;

    internal ToolCallRun ToolRun { get; } = new();

    /// <summary>True while output produced for the abandoned turn must stay hidden.</summary>
    internal bool IsSuppressed => Volatile.Read(ref _suppressOutput) != 0;

    internal void Suppress() => Interlocked.Exchange(ref _suppressOutput, 1);

    internal void ClearSuppression() => Interlocked.Exchange(ref _suppressOutput, 0);
}
