using Sancho.Agents;
using Sancho.History;
using Terminal.Gui.Drawing;
using Terminal.Gui.Text;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Sancho.UI;

internal sealed class HistoryPanel : FrameView
{
    private readonly AgentList _agents;
    private Agent? _shownAgent;
    private IReadOnlyList<HistoryLine> _rows = [];
    private int _rowsWidth;
    private bool _stale = true;
    private bool _following = true;
    private int _top;

    public HistoryPanel(AgentList agents)
    {
        _agents = agents;
        _shownAgent = agents.Selected;
        Title = "History";
        CanFocus = false;
        _agents.Changed += OnChanged;
    }

    public void ScrollUp()
    {
        var top = TopRow();
        if (top == 0)
        {
            return;
        }

        _top = Math.Max(0, top - Page);
        _following = false;
        SetNeedsDraw();
    }

    public void ScrollDown()
    {
        var top = TopRow();
        var maxTop = MaxTop();
        _top = Math.Min(maxTop, top + Page);
        _following = _top == maxTop;
        SetNeedsDraw();
    }

    public void JumpToNewest()
    {
        _following = true;
        TopRow();
        SetNeedsDraw();
    }

    internal static IReadOnlyList<HistoryLine> Wrap(IReadOnlyList<HistoryLine> lines, int width)
    {
        if (width <= 0)
        {
            return [];
        }

        var rows = new List<HistoryLine>();
        foreach (var line in lines)
        {
            var pieces = TextFormatter.WordWrapText(line.Text.Replace("\t", "    "), width);
            if (pieces.Count == 0)
            {
                // WordWrapText gives no pieces for an empty line, but the line still takes one row.
                pieces = [""];
            }

            rows.AddRange(pieces.Select(piece => new HistoryLine(piece, line.Style)));
        }

        return rows;
    }

    protected override bool OnDrawingContent(DrawContext? context)
    {
        var rows = Rows();
        var top = TopRow();
        var normal = GetAttributeForRole(VisualRole.Normal);
        var dim = new Attribute(new Color(ColorName16.DarkGray), normal.Background);
        var error = new Attribute(new Color(ColorName16.Red), normal.Background);
        for (var row = 0; row < Viewport.Height && top + row < rows.Count; row++)
        {
            var line = rows[top + row];
            SetAttribute(line.Style switch
            {
                HistoryLineStyle.Dim => dim,
                HistoryLineStyle.Error => error,
                _ => normal,
            });
            Move(0, row);
            AddStr(line.Text);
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
        if (_agents.Selected != _shownAgent)
        {
            // A newly selected Agent shows its newest lines.
            _shownAgent = _agents.Selected;
            _following = true;
        }

        _stale = true;
        SetNeedsDraw();
    }

    private IReadOnlyList<HistoryLine> Lines()
    {
        if (_shownAgent is null)
        {
            return [];
        }

        if (_shownAgent.UnavailableReason is { } reason)
        {
            return [new HistoryLine(reason, HistoryLineStyle.Error)];
        }

        return _shownAgent.HistoryLines();
    }

    private IReadOnlyList<HistoryLine> Rows()
    {
        if (_stale || Viewport.Width != _rowsWidth)
        {
            _rows = Wrap(Lines(), Viewport.Width);
            _rowsWidth = Viewport.Width;
            _stale = false;
        }

        return _rows;
    }

    // Brings _top up to date with the rows and the viewport, so drawing and scrolling both start from where the view really is.
    private int TopRow()
    {
        var maxTop = MaxTop();
        _top = _following ? maxTop : Math.Min(_top, maxTop);
        return _top;
    }

    private int MaxTop() => Math.Max(0, Rows().Count - Viewport.Height);

    private int Page => Math.Max(1, Viewport.Height - 1);
}
