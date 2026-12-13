using Sancho.Console.Input;

namespace Sancho.Console;

internal sealed record AgentDescriptor(
    string Id,
    int Number,
    string DisplayName,
    string? ParentId = null);

internal enum OthersSubscription
{
    NotSubscribed,
    Live,
    Muted
}

internal readonly record struct AgentRowState(
    bool MicMuted,
    OthersSubscription Others);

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
        new(MicMuted: false, Others: OthersSubscription.NotSubscribed);

    internal AgentPane(Display display, AgentDescriptor descriptor)
    {
        Id = descriptor.Id;
        Number = descriptor.Number;
        DisplayName = descriptor.DisplayName;
        ParentId = descriptor.ParentId;
        History = new Display.HistoryPanel(display, this);
        Transcript = new Display.TranscriptPanel(display, this);
        InputRow = new Display.InputPanel(display, this);
    }

    internal string Id { get; }
    internal string? ParentId { get; }
    internal int Number { get; }
    internal string DisplayName { get; private set; }
    internal Display.HistoryPanel History { get; }
    internal Display.TranscriptPanel Transcript { get; }
    internal Display.InputPanel InputRow { get; }
    internal void Rename(string displayName) => DisplayName = displayName;
    internal ScrollViewport ChatViewport { get; } = new();
    internal ScrollViewport QueueViewport { get; } = new();
    internal ChatFoldCache ChatFold { get; } = new();
    internal QueueFoldCache QueueFold { get; } = new();
    internal int ChatAppended;
    internal int ChatTrimmed;
    internal int QueueAppended;
    internal int QueueTrimmed;
}