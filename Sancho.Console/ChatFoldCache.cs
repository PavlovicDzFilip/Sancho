namespace Sancho.Console;

/// <summary>
/// Keeps the chat's pre-folded display rows in step with the retained raw lines.
/// It folds cold, on a content-width change and incrementally for appended raw
/// lines; front trims are recorded at the mutation site and applied here. Every
/// path reports the appended anchor in folded display rows, measured at the
/// current width.
/// </summary>
internal sealed class ChatFoldCache
{
    private readonly List<StyledLine> _rows = [];
    private readonly List<(StyledLine Line, int Rows)> _spans = [];
    private int _width = -1;
    private int _pendingTrimmed;

    /// <summary>Cumulative raw lines folded; the deterministic work counter tests pin.</summary>
    internal int LinesFolded { get; private set; }

    /// <summary>Records one raw line dropped from the retained front before the next refresh.</summary>
    internal void NoteTrimmed() => _pendingTrimmed++;

    /// <summary>
    /// Brings the cached rows in step with <paramref name="lines"/> at
    /// <paramref name="width"/> and reports the rows plus the display-row span of
    /// the raw lines appended since the previous refresh. <paramref name="rawAppended"/>
    /// is used only when there is no baseline to derive the append from.
    /// </summary>
    internal FoldedRows Refresh(IReadOnlyList<StyledLine> lines, int width, int rawAppended)
    {
        if (_width < 0)
            return FullFold(lines, width, rawAppended);

        // The baseline is measured before it is discarded: retained lines since
        // the last refresh, plus the front lines dropped since then.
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

        // Drop the trimmed front rows and span entries, then fold only the tail.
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
