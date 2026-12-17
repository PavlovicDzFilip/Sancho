using System.Text;
using Sancho.Agents;
using Sancho.History;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.Text;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sancho.UI;

internal sealed class HistoryPanel : FrameView
{
    private const string TitleLabel = "History";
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
        // A "_" in the directory would otherwise be taken as a hotkey marker and dropped from the title.
        HotKeySpecifier = new Rune(0xffff);
        UpdateTitle();
        CanFocus = false;
        _agents.Changed += OnChanged;
        FrameChanged += (_, _) => UpdateTitle();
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

    internal static string TitleFor(string? directory, int panelWidth)
    {
        if (directory is null)
        {
            return TitleLabel;
        }

        var title = $"{TitleLabel} · {directory}";
        // The border's corners and bars take four of the panel's columns; the title gets the rest.
        var columns = panelWidth - 4;
        if (panelWidth <= 0 || title.GetColumns() <= columns)
        {
            return title;
        }

        var shortened = $"{TitleLabel} · …";
        var room = columns - shortened.GetColumns();
        var used = 0;
        var start = directory.Length;
        foreach (var rune in directory.EnumerateRunes().Reverse())
        {
            used += rune.GetColumns();
            if (used > room)
            {
                break;
            }

            start -= rune.Utf16SequenceLength;
        }

        return shortened + directory[start..];
    }

    protected override bool OnDrawingContent(DrawContext? context)
    {
        var rows = Rows();
        var top = TopRow();
        var normal = GetAttributeForRole(VisualRole.Normal);
        for (var row = 0; row < Viewport.Height && top + row < rows.Count; row++)
        {
            var line = rows[top + row];
            SetAttribute(HistoryColors.For(line.Style, normal));
            Move(0, row);
            AddStr(line.Text);
        }

        return true;
    }

    protected override bool OnMouseEvent(Mouse mouse)
    {
        if (mouse.Flags.HasFlag(MouseFlags.WheeledUp))
        {
            ScrollUp();
            return true;
        }

        if (mouse.Flags.HasFlag(MouseFlags.WheeledDown))
        {
            ScrollDown();
            return true;
        }

        return base.OnMouseEvent(mouse);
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
            UpdateTitle();
        }

        _stale = true;
        SetNeedsDraw();
    }

    private void UpdateTitle() => Title = TitleFor(_shownAgent?.Directory, Frame.Width);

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
