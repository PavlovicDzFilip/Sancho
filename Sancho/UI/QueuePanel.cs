using Sancho.Agents;
using Sancho.Audio;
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
    public int LineCount => CurrentLines().Count;

    // Oldest first, labelled like History. With more lines than fit, the first line is a dim "+N more" and the newest 4 follow.
    internal static IReadOnlyList<HistoryLine> Lines(IReadOnlyList<Message> queue, IReadOnlyList<Input>? speaking = null)
    {
        var lines = queue.Select(HistoryView.MessageLine).ToList();
        if (speaking is not null)
        {
            if (speaking.Contains(Input.Me))
            {
                lines.Add(HistoryView.MessageLine(new Message(MessageLabel.Me, "speaking…")));
            }

            if (speaking.Contains(Input.Others))
            {
                lines.Add(HistoryView.MessageLine(new Message(MessageLabel.Others, "speaking…")));
            }
        }

        if (lines.Count <= MaxLines)
        {
            return lines;
        }

        var hidden = lines.Count - (MaxLines - 1);
        return [new HistoryLine($"+{hidden} more", HistoryLineStyle.Dim), .. lines.Skip(hidden)];
    }

    protected override bool OnDrawingContent(DrawContext? context)
    {
        var lines = CurrentLines();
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

    private IReadOnlyList<HistoryLine> CurrentLines() =>
        Lines(_agents.Selected?.Queue ?? [], _agents.SpeakingFor(_agents.Selected));

    private void OnChanged()
    {
        Visible = LineCount > 0;
        // The History above changes height with the Queue.
        SuperView?.SetNeedsLayout();
        SetNeedsDraw();
    }
}
