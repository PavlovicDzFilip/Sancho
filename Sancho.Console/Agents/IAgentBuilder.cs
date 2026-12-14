namespace Sancho.Console.Agents;

public sealed record AgentPermission(string Value, string Label);

public interface IAgentBuilder
{
    string Name { get; }
    IReadOnlyList<AgentPermission> Permissions { get; }
    IAgent Build(AgentConfig config);
}