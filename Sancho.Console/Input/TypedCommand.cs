namespace Sancho.Console.Input;

/// <summary>
/// The delivery intent of one committed typed draft. It lives in <c>Input</c>
/// because that module owns the typed-draft vocabulary (<see cref="DraftText"/>,
/// <see cref="InputCommand"/>): a draft becomes one intent, and the Orchestrator
/// owns what each intent does. Parsing is pure and depends on the BCL only, so
/// prefix policy never leaks into the key reader or the display.
/// </summary>
internal abstract record TypedCommand
{
    /// <summary>Trimmed text with no prefix: delivered exactly as today.</summary>
    internal sealed record Ordinary(string Text) : TypedCommand;

    /// <summary>A <c>!</c> payload to run on the local command lane.</summary>
    internal sealed record LocalExecution(string Command) : TypedCommand;

    /// <summary>A <c>/</c> payload to forward verbatim to the agent.</summary>
    internal sealed record AgentMessage(string Message) : TypedCommand;

    /// <summary>A lone <c>!</c>: nothing to run.</summary>
    internal sealed record EmptyLocal : TypedCommand;

    /// <summary>A lone <c>/</c>: nothing to send.</summary>
    internal sealed record EmptyAgent : TypedCommand;

    /// <summary>A <c>!</c> payload containing a line break (only reachable by paste).</summary>
    internal sealed record InvalidLocal : TypedCommand;

    /// <summary>
    /// Classifies a committed draft. It trims the draft itself, so leading
    /// whitespace can never disable a prefix even when a caller passes raw text.
    /// </summary>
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
            // The whole trimmed draft, including internal spaces and newlines:
            // the agent must see a leading slash byte-for-byte.
            return trimmed.Length == 1 ? new EmptyAgent() : new AgentMessage(trimmed);
        }

        return new Ordinary(trimmed);
    }
}
