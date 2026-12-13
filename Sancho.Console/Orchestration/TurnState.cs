namespace Sancho.Console.Orchestration;

internal sealed class TurnState
{
    private int _suppressOutput;

    internal ToolCallRun ToolRun { get; } = new();


    internal bool IsSuppressed => Volatile.Read(ref _suppressOutput) != 0;

    internal void Suppress() => Interlocked.Exchange(ref _suppressOutput, 1);

    internal void ClearSuppression() => Interlocked.Exchange(ref _suppressOutput, 0);
}