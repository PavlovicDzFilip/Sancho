namespace Sancho.Console;

/// <summary>
/// The redirected output contract: help once, each event once, status only when
/// its text changes, and never the live partial, the pending marker or the
/// meter. No escape bytes leave this class.
/// </summary>
internal sealed class PlainOutput(TextWriter output)
{
    private bool _helpWritten;
    private bool _doneWritten;
    private readonly Dictionary<string, string> _lastStatus = new(StringComparer.Ordinal);

    internal void Help(IReadOnlyList<string> lines)
    {
        if (_helpWritten)
            return;
        _helpWritten = true;
        foreach (var line in lines)
            output.WriteLine(StyledText.ToPlain(line));
    }

    /// <summary>Writes one chat/event line exactly once.</summary>
    internal void Line(string text) => output.WriteLine(StyledText.ToPlain(text));

    /// <summary>Writes an agent-prefixed line when this run has multiple agents.</summary>
    internal void Line(string agentId, string agentName, string text, bool labelAgents)
        => Line(labelAgents ? $"[{agentName}] {text}" : text);

    /// <summary>Writes the status only when its plain text changes.</summary>
    internal void Status(string text)
    {
        Status("agent", "agent", text, labelAgents: false);
    }

    /// <summary>Deduplicates status independently for each agent.</summary>
    internal void Status(string agentId, string agentName, string text, bool labelAgents)
    {
        if (_lastStatus.TryGetValue(agentId, out var last) && last == text)
            return;
        _lastStatus[agentId] = text;
        Line(agentId, agentName, text, labelAgents);
    }

    /// <summary>Writes the farewell line once.</summary>
    internal void Done()
    {
        if (_doneWritten)
            return;
        _doneWritten = true;
        output.WriteLine("✅ Done.");
    }
}
