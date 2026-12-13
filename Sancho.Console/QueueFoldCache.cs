namespace Sancho.Console;

internal sealed class QueueFoldCache
{
    private IReadOnlyList<StyledLine>? _queue;
    private string? _delta;
    private string? _hint;
    private string? _hintAnsi;
    private int _width = -1;
    private IReadOnlyList<StyledLine> _rows = [];


    internal int LinesFolded { get; private set; }


    internal FoldedRows Refresh(
        IReadOnlyList<StyledLine> queue,
        string? delta,
        string? hint,
        string? hintAnsi,
        int width,
        int rawAppended)
    {
        if (_width == width && InputsEqual(queue, delta, hint, hintAnsi))
            return new FoldedRows(_rows, 0);

        var (folded, foldedLines) = ComposeCore(queue, delta, hint, hintAnsi, width, rawAppended);
        _queue = queue;
        _delta = delta;
        _hint = hint;
        _hintAnsi = hintAnsi;
        _width = width;
        _rows = folded.Rows;
        LinesFolded += foldedLines;
        return folded;
    }


    internal static FoldedRows Compose(
        IReadOnlyList<StyledLine> queue,
        string? delta,
        string? hint,
        string? hintAnsi,
        int width,
        int rawAppended)
        => ComposeCore(queue, delta, hint, hintAnsi, width, rawAppended).Folded;

    private static (FoldedRows Folded, int FoldedLines) ComposeCore(
        IReadOnlyList<StyledLine> queue,
        string? delta,
        string? hint,
        string? hintAnsi,
        int width,
        int rawAppended)
    {
        var rows = new List<StyledLine>();
        var queuedSpans = new int[queue.Count];
        for (var i = 0; i < queue.Count; i++)
        {
            var folded = TextFold.FoldLine(new StyledLine($"  ⏳ {queue[i].Text}", queue[i].Ansi), width);
            queuedSpans[i] = folded.Count;
            rows.AddRange(folded);
        }

        var foldedLines = queue.Count;
        if (!string.IsNullOrEmpty(delta))
        {
            rows.AddRange(TextFold.FoldLine(new StyledLine($"  ▶ {delta}"), width));
            foldedLines++;
        }
        else if (rows.Count == 0 && !string.IsNullOrEmpty(hint))
        {
            rows.AddRange(TextFold.FoldLine(new StyledLine($"  {hint}", hintAnsi), width));
            foldedLines++;
        }

        var appended = TextFold.SpanOfLast(queuedSpans, rawAppended);
        return (new FoldedRows(rows, appended), foldedLines);
    }

    private bool InputsEqual(
        IReadOnlyList<StyledLine> queue, string? delta, string? hint, string? hintAnsi)
    {
        if (_queue is null)
            return false;


        if (!ReferenceEquals(_queue, queue))
        {
            if (_queue.Count != queue.Count)
                return false;
            for (var i = 0; i < queue.Count; i++)
            {
                if (_queue[i] != queue[i])
                    return false;
            }
        }


        var hintAffectsRows = queue.Count == 0 && string.IsNullOrEmpty(delta);
        return _delta == delta
               && (!hintAffectsRows || (_hint == hint && _hintAnsi == hintAnsi));
    }
}