using Sancho.Console.Input;

namespace Sancho.Console;

/// <summary>Identity and static labels for one agent's pane.</summary>
internal sealed record AgentDescriptor(string Id, int Number, string DisplayName);

/// <summary>The status glyph source for one agent's roster row.</summary>
internal enum AgentStatus
{
    Ready,
    Working,
    Error,
    Stopped,
}

/// <summary>Whether the agent subscribes to the Others stream, and if so its gate.</summary>
internal enum OthersSubscription
{
    NotSubscribed,
    Live,
    Muted,
}

/// <summary>The dynamic half of an agent's roster row; Display composes the static half.</summary>
internal readonly record struct AgentRowState(
    AgentStatus Status,
    bool MicMuted,
    OthersSubscription Others);

/// <summary>The focus ring's current panel; selection is separate, in Display.</summary>
internal enum FocusPanel
{
    Normal,
    Agents,
    Help,
}

/// <summary>
/// One agent's view state: its chat history, queue/hint/status snapshot, draft
/// and availability, scroll viewports, fold caches, append counters and dynamic
/// row state. <see cref="Display"/> owns the panes and delegates its selected
/// seams here, so no view state is shared between agents.
/// </summary>
internal sealed class AgentPane
{
    internal readonly List<StyledLine> ChatLines = [];
    internal IReadOnlyList<StyledLine> QueueSnapshot = [];
    internal string? CurrentDelta;
    internal string? HintText;
    internal Display.HistoryColor? HintColor;
    internal string? StatusText;
    internal Display.HistoryColor? StatusColor;
    internal readonly DraftText Draft = new();
    internal bool Available = true;
    internal IReadOnlyList<StyledLine>? LastRenderedChat;
    internal AgentRowState RowState =
        new(Status: AgentStatus.Ready, MicMuted: false, Others: OthersSubscription.NotSubscribed);

    internal AgentPane(Display display, AgentDescriptor descriptor)
    {
        Id = descriptor.Id;
        Number = descriptor.Number;
        DisplayName = descriptor.DisplayName;
        History = new Display.HistoryPanel(display, this);
        Transcript = new Display.TranscriptPanel(display, this);
        InputRow = new Display.InputPanel(display, this);
    }

    internal string Id { get; }
    internal int Number { get; }
    internal string DisplayName { get; }
    internal Display.HistoryPanel History { get; }
    internal Display.TranscriptPanel Transcript { get; }
    internal Display.InputPanel InputRow { get; }
    internal ScrollViewport ChatViewport { get; } = new();
    internal ScrollViewport QueueViewport { get; } = new();
    internal ChatFoldCache ChatFold { get; } = new();
    internal QueueFoldCache QueueFold { get; } = new();
    internal int ChatAppended;
    internal int ChatTrimmed;
    internal int QueueAppended;
    internal int QueueTrimmed;
}
