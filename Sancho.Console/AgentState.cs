using Sancho.Console.Input;

namespace Sancho.Console;

public class AgentState
{
    public AgentState()
    {
    }

    public string Name { get; private set; }
    public string Directory { get; private set; }
    public bool MuteUser { get; private set; }
    public bool MuteOthers { get; private set; }
    public IReadOnlyCollection<HistoryLine> Lines { get; }
    public string DraftText { get; private set; } // typed input for the current agent
    public IReadOnlyCollection<QueuedMessage> QueuedMessages { get; }
}

public record HistoryLine(string Text);

public record QueuedMessage(string Text);

public sealed record AgentConfig(string Name, string Backend, string Directory, string SessionId, string Permission)
{
    public IReadOnlyList<string> AdditionalArguments { get; init; } = Array.Empty<string>();
    public bool Others { get; init; } // TODO: Remove? 
    // TODO: Store mute state
}