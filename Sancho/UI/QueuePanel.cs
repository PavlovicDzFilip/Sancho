using Sancho.Agents;
using Sancho.History;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;

namespace Sancho.UI;

// The Selected Agent's Queue, between the status line and the input line. It takes no rows while the Queue is empty.
internal sealed class QueuePanel : View
{
    public const int MaxLines = 5;

    private readonly AgentList _agents;

    public QueuePanel(AgentList agents)
    {
        _agents = agents;
        CanFocus = false;
        Height = Dim.Func(_ => LineCount);
        Visible = LineCount > 0;
        _agents.Changed += OnChanged;
    }

    // The rows the panel takes; MainWindow's layout reads it too, so the History above it never works from a stale size.
    public int LineCount => Lines(_agents.Selected?.Queue ?? []).Count;

    // Oldest first, labelled like History. With more Messages than fit, the first line is a dim "+N more" and the newest 4 follow.
    internal static IReadOnlyList<HistoryLine> Lines(IReadOnlyList<Message> queue)
    {
        if (queue.Count <= MaxLines)
        {
            return [.. queue.Select(HistoryView.MessageLine)];
        }

        var hidden = queue.Count - (MaxLines - 1);
        return [new HistoryLine($"+{hidden} more", HistoryLineStyle.Dim), .. queue.Skip(hidden).Select(HistoryView.MessageLine)];
    }

    protected override bool OnDrawingContent(DrawContext? context)
    {
        var lines = Lines(_agents.Selected?.Queue ?? []);
        var normal = GetAttributeForRole(VisualRole.Normal);
        for (var row = 0; row < lines.Count; row++)
        {
            SetAttribute(HistoryColors.For(lines[row].Style, normal));
            Move(0, row);
            AddStr(lines[row].Text);
        }

        return true;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _agents.Changed -= OnChanged;
        }

        base.Dispose(disposing);
    }

    private void OnChanged()
    {
        Visible = LineCount > 0;
        // The History above changes height with the Queue.
        SuperView?.SetNeedsLayout();
        SetNeedsDraw();
    }
}
