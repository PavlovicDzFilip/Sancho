using System.Diagnostics;

namespace Sancho.Console;

/// <summary>
/// One rendered cell: text plus an optional ANSI prefix. This is the neutral
/// boundary type between the display state and the frame; the frame module
/// never names <see cref="Display"/>.
/// </summary>
public readonly record struct FrameCell(string Text, string? Ansi = null);

/// <summary>One sidebar control line and the action it documents.</summary>
public enum LegendAction
{
    Interrupt,
    Quit,
    Mute,
    SwitchFocus,
    SendDraft,
    DiscardDraft,
}

public readonly record struct LegendEntry(LegendAction Action, string Text);

/// <summary>
/// Everything the frame needs for one paint. Pure data: no console access, no
/// geometry. <see cref="Display"/> fills it from its own state each frame.
/// </summary>
public sealed record WorkspaceState
{
    public IReadOnlyList<FrameCell> Chat { get; init; } = [];
    public IReadOnlyList<FrameCell> Queue { get; init; } = [];
    public string? Delta { get; init; }
    public FrameCell? Hint { get; init; }
    public FrameCell Meters { get; init; } = new("", null);
    public FrameCell Status { get; init; } = new("", null);
    public string? Draft { get; init; }
    public string Placeholder { get; init; } = WorkspaceFrame.DefaultPlaceholder;
    /// <summary>Whether the input box can accept a commit; false shows the notice.</summary>
    public bool InputAvailable { get; init; } = true;
    public FocusPane Focus { get; init; } = FocusPane.Input;
    public IReadOnlyList<LegendEntry> Legend { get; init; } = [];
}

/// <summary>
/// Turns a <see cref="WorkspaceState"/> and a <see cref="Layout"/> into the rows
/// of the full screen. Pure and dependency-free so it runs in tests without a
/// terminal; <see cref="Display"/> owns the escape-sequence writes.
/// </summary>
public static class WorkspaceFrame
{
    /// <summary>The input row's placeholder, single-sourced here for the frame and the panel.</summary>
    public const string DefaultPlaceholder = "Type a message…";

    private const string Reset = "\e[0m";
    private const string Dim = "\e[38;5;240m";
    internal const string QueuePrefix = "  ⏳ ";
    private const string DeltaPrefix = "  ▶ ";
    private const string TooSmallNotice = "Terminal too small — please resize";

    /// <summary>The single source of the sidebar controls for a run.</summary>
    public static IReadOnlyList<LegendEntry> ComposeLegend(bool notes, bool keysAvailable)
    {
        if (!keysAvailable)
            return [new LegendEntry(LegendAction.Quit, "Ctrl+C — quit")];

        var entries = new List<LegendEntry>();
        // Interrupt only exists with an agent turn to abandon.
        if (!notes)
            entries.Add(new LegendEntry(LegendAction.Interrupt, "Ctrl+C — interrupt"));
        entries.Add(new LegendEntry(LegendAction.Quit, "Ctrl+C x2 — quit"));
        entries.Add(new LegendEntry(LegendAction.Mute, "F2 — mute mic"));
        entries.Add(new LegendEntry(LegendAction.SwitchFocus, "Tab — switch pane"));
        entries.Add(new LegendEntry(LegendAction.SendDraft, "Type — Enter send"));
        entries.Add(new LegendEntry(LegendAction.DiscardDraft, "Esc — clear draft"));
        return entries;
    }

    /// <summary>Composes the complete screen for either layout case.</summary>
    public static IReadOnlyList<string> Compose(WorkspaceState state, Layout layout)
    {
        return layout switch
        {
            PaneLayout pane => ComposePanes(state, pane),
            TooSmall tooSmall => ComposeTooSmall(tooSmall),
            // A new layout case must be added here and sampled by the reflection
            // test; the switch over an abstract base is not provably exhaustive.
            _ => throw new UnreachableException($"Unhandled layout subtype: {layout.GetType().Name}"),
        };
    }

    /// <summary>
    /// The queue-strip rows shared by the interactive frame and the plain
    /// compatibility path: queued lines, the live delta, or the idle hint.
    /// </summary>
    public static IReadOnlyList<string> ComposeQueueRows(
        IReadOnlyList<FrameCell> queued, string? delta, FrameCell? hint, int width)
    {
        var lines = new List<string>();
        foreach (var q in queued)
        {
            foreach (var row in Wrap(QueuePrefix + q.Text, width))
                lines.Add(Apply(q.Ansi, row));
        }

        if (delta is { Length: > 0 })
        {
            foreach (var row in Wrap(DeltaPrefix + delta, width))
                lines.Add(row);
        }
        else if (lines.Count == 0 && hint is FrameCell { Text.Length: > 0 } h)
        {
            foreach (var row in Wrap("  " + h.Text, width))
                lines.Add(Apply(h.Ansi, row));
        }

        return lines;
    }

    /// <summary>Keeps the newest rows that fit and replaces the hidden head with a count.</summary>
    public static IReadOnlyList<string> FitQueueRows(IReadOnlyList<string> lines, int capacity)
    {
        if (capacity <= 0 || lines.Count <= capacity)
            return lines;

        var keep = capacity - 1;
        var hidden = lines.Count - keep;
        var fitted = new List<string>(capacity) { $"+{hidden} more" };
        for (var i = lines.Count - keep; i < lines.Count; i++)
            fitted.Add(lines[i]);
        return fitted;
    }

    private static IReadOnlyList<string> ComposePanes(WorkspaceState state, PaneLayout pane)
    {
        var chatRows = ComposeChatRows(state.Chat, pane.Chat.Width, pane.Chat.Height);
        var queueRows = FitQueueRows(
            ComposeQueueRows(state.Queue, state.Delta, state.Hint, pane.Queue.Width),
            pane.Queue.Height);

        var rows = new string[pane.Height];
        for (var row = 0; row < pane.Height; row++)
            rows[row] = LeftColumn(state, pane, row) + "│" + RightColumn(state, pane, row, chatRows, queueRows);
        return rows;
    }

    private static IReadOnlyList<string> ComposeTooSmall(TooSmall tooSmall)
    {
        var rows = new string[Math.Max(tooSmall.Height, 1)];
        for (var row = 0; row < rows.Length; row++)
            rows[row] = "";

        var top = rows.Length / 2;
        var left = Math.Max(0, (tooSmall.Width - TooSmallNotice.Length) / 2);
        rows[top] = new string(' ', left) + TooSmallNotice;
        return rows;
    }

    /// <summary>
    /// Wraps the newest chat cells until the pane is full. Earlier history is
    /// never shown, so it is not wrapped: a bounded history stays cheap on the
    /// 10 Hz repaint path.
    /// </summary>
    private static List<string> ComposeChatRows(
        IReadOnlyList<FrameCell> chat, int width, int capacity)
    {
        var lines = new List<string>();
        for (var i = chat.Count - 1; i >= 0 && lines.Count < capacity; i--)
        {
            var cell = chat[i];
            var wrapped = Wrap(cell.Text, width);
            for (var row = wrapped.Count - 1; row >= 0; row--)
                lines.Add(Apply(cell.Ansi, wrapped[row]));
        }

        lines.Reverse();
        if (lines.Count > capacity)
            lines.RemoveRange(0, lines.Count - capacity);
        return lines;
    }

    private static string LeftColumn(WorkspaceState state, PaneLayout pane, int row)
    {
        var legendRow = row - pane.Legend.Top;
        var text = legendRow >= 0 && legendRow < state.Legend.Count
            ? state.Legend[legendRow].Text
            : "";
        return PadRight(text, pane.Sidebar.Width);
    }

    private static string RightColumn(
        WorkspaceState state,
        PaneLayout pane,
        int row,
        IReadOnlyList<string> chatRows,
        IReadOnlyList<string> queueRows)
    {
        if (row < pane.Chat.Height)
        {
            var offset = pane.Chat.Height - chatRows.Count;
            return row < offset ? "" : chatRows[row - offset];
        }

        if (row == pane.Meters.Top)
            return Apply(state.Meters.Ansi, state.Meters.Text);

        if (row == pane.Status.Top)
        {
            var suffix = "   focus: " + FocusLabel(state.Focus);
            return Apply(state.Status.Ansi, state.Status.Text + suffix);
        }

        if (row == pane.Separator.Top)
            return new string('─', pane.Separator.Width);

        if (row >= pane.Queue.Top && row < pane.Queue.Top + pane.Queue.Height)
        {
            var offset = pane.Queue.Height - queueRows.Count;
            var index = row - pane.Queue.Top;
            return index < offset ? "" : queueRows[index - offset];
        }

        if (row == pane.Input.Top)
            return ComposeInput(state, pane.Input.Width);

        return "";
    }

    private static string ComposeInput(WorkspaceState state, int width)
    {
        const string UnavailableNotice = "⏸ input unavailable";
        var marker = state.Focus == FocusPane.Input ? "❯ " : "> ";

        if (!state.InputAvailable)
        {
            // No brightened marker. Keep the draft's tail so a refused commit is
            // still visible instead of silently vanishing.
            var kept = state.Draft is { Length: > 0 } keptDraft && width > UnavailableNotice.Length + 1
                ? " " + Tail(keptDraft, width - UnavailableNotice.Length - 1)
                : "";
            return Dim + UnavailableNotice + kept + Reset;
        }

        if (state.Draft is { Length: > 0 } draft)
        {
            // Clip a long single line to its tail so it cannot spill past the
            // pane; the caret stays last.
            return marker + Tail(draft, width - marker.Length - 1) + "▌";
        }

        return Dim + marker + state.Placeholder + Reset;
    }

    /// <summary>The last <paramref name="count"/> characters, or empty when none fit.</summary>
    private static string Tail(string text, int count)
    {
        if (count <= 0)
            return "";
        return text.Length <= count ? text : text[^count..];
    }

    private static string FocusLabel(FocusPane focus) => focus switch
    {
        FocusPane.Sidebar => "sidebar",
        FocusPane.Chat => "chat",
        FocusPane.Input => "input",
        // Sancho.Console treats CS8524 as an error, which fires for unnamed enum
        // values even when every named case is covered; the enum-set pin test is
        // what fails when a pane is added.
        _ => throw new UnreachableException($"Unhandled focus pane: {focus}"),
    };

    private static string Apply(string? ansi, string text)
        => ansi is null ? text : ansi + text + Reset;

    private static string PadRight(string text, int width)
    {
        if (text.Length >= width)
            return text[..width];
        return text + new string(' ', width - text.Length);
    }

    private static List<string> Wrap(string text, int width)
    {
        var result = new List<string>();
        if (width <= 0)
        {
            result.Add(text);
            return result;
        }

        var remaining = text.AsSpan();
        while (remaining.Length > 0)
        {
            var take = Math.Min(remaining.Length, width);
            result.Add(remaining[..take].ToString());
            remaining = remaining[take..];
        }

        return result;
    }
}
