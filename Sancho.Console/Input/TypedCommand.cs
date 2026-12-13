namespace Sancho.Console.Input;

internal abstract record TypedCommand
{
    internal sealed record Ordinary(string Text) : TypedCommand;


    internal sealed record LocalExecution(string Command) : TypedCommand;


    internal sealed record AgentMessage(string Message) : TypedCommand;


    internal sealed record EmptyLocal : TypedCommand;


    internal sealed record EmptyAgent : TypedCommand;


    internal sealed record InvalidLocal : TypedCommand;


    internal static TypedCommand Parse(string draft)
    {
        var trimmed = draft.Trim();

        if (trimmed.StartsWith('!'))
        {
            var payload = trimmed[1..].Trim();
            if (payload.Length == 0)
                return new EmptyLocal();
            if (payload.IndexOfAny(['\n', '\r']) >= 0)
                return new InvalidLocal();
            return new LocalExecution(payload);
        }

        if (trimmed.StartsWith('/'))
        {
            return trimmed.Length == 1 ? new EmptyAgent() : new AgentMessage(trimmed);
        }

        return new Ordinary(trimmed);
    }
}