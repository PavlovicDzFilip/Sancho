namespace Sancho.Console.Agents;

public interface IAgent
{
    string? SessionId { get; }
    IAsyncEnumerable<AgentEvent> RunAsync(CancellationToken ct = default);
    void Send(string message);
    bool Interrupt();
}