namespace Sancho.Console.Agents;

public sealed record AgentConfig(string Name, string Backend, string Directory)
{
    public string? SessionId { get; init; }
    public string? Permission { get; init; }
    public IReadOnlyList<string> AdditionalArguments { get; init; } = Array.Empty<string>();
    public bool Others { get; init; }
}