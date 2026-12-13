namespace Sancho.Console;

internal sealed class ChatFoldCache
{
    private readonly List<StyledLine> _rows = [];
    private readonly List<(StyledLine Line, int Rows)> _spans = [];
    private int _width = -1;
    private int _pendingTrimmed;


    internal int LinesFolded { get; private set; }


    internal void NoteTrimmed() => _pendingTrimmed++;


    internal FoldedRows Refresh(IReadOnlyList<StyledLine> lines, int width, int rawAppended)
    {
        if (_width < 0)
            return FullFold(lines, width, rawAppended);


        if (width != _width)
            return FullFold(lines, width, lines.Count - _spans.Count + _pendingTrimmed);

        var trimmed = _pendingTrimmed;
        var surviving = _spans.Count - trimmed;
        var desynced =
            trimmed > _spans.Count
            || surviving > lines.Count
            || (surviving > 0 && lines.Count > 0 && _spans[trimmed].Line != lines[0]);

        if (desynced)
            return FullFold(lines, width, rawAppended);


        var droppedRows = 0;
        for (var i = 0; i < trimmed; i++)
            droppedRows += _spans[i].Rows;
        if (droppedRows > 0)
            _rows.RemoveRange(0, droppedRows);
        _spans.RemoveRange(0, trimmed);
        _pendingTrimmed = 0;

        var appended = 0;
        var newLines = lines.Count - _spans.Count;
        for (var i = _spans.Count; i < lines.Count; i++)
        {
            var folded = TextFold.FoldLine(lines[i], width);
            _spans.Add((lines[i], folded.Count));
            _rows.AddRange(folded);
            appended += folded.Count;
        }

        LinesFolded += newLines;
        return new FoldedRows(_rows, appended);
    }

    private FoldedRows FullFold(IReadOnlyList<StyledLine> lines, int width, int appendedRaw)
    {
        var (rows, spans) = TextFold.FoldStyledWithSpans(lines, width);
        _rows.Clear();
        _rows.AddRange(rows);
        _spans.Clear();
        for (var i = 0; i < spans.Count; i++)
            _spans.Add((lines[i], spans[i]));

        _pendingTrimmed = 0;
        _width = width;

        LinesFolded += lines.Count;
        return new FoldedRows(_rows, TextFold.SpanOfLast(spans, appendedRaw));
    }
}