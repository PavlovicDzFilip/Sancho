namespace Sancho.Console.Agents;

public abstract record AgentEvent
{
    public sealed record Ready : AgentEvent
    {
        public static readonly Ready Instance = new();

        private Ready()
        {
        }
    }


    public sealed record AssistantText(string Text) : AgentEvent;


    public sealed record ToolUse(string Name, string InputPreview) : AgentEvent;


    public sealed record ToolResult(string ToolId, bool IsError) : AgentEvent;


    public sealed record TurnComplete : AgentEvent
    {
        public static readonly TurnComplete Instance = new();

        private TurnComplete()
        {
        }
    }


    public sealed record TurnInterrupted : AgentEvent
    {
        public static readonly TurnInterrupted Instance = new();

        private TurnInterrupted()
        {
        }
    }


    public sealed record TurnStart : AgentEvent
    {
        public static readonly TurnStart Instance = new();

        private TurnStart()
        {
        }
    }


    public sealed record Status(string Message, AgentStatusKind Kind) : AgentEvent;


    public sealed record Error(string Message) : AgentEvent;
}

public enum AgentStatusKind
{
    Info,
    Stderr
}