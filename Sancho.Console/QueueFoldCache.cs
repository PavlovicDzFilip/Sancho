namespace Sancho.Console;

/// <summary>
/// Produces the queue pane's folded rows from the queued lines, live delta and
/// hint, reuses them while those inputs and the width are equal, and converts a
/// raw appended queued-line count into its folded display-row span. One
/// composer serves the cached refresh and the cold path.
/// </summary>
internal sealed class QueueFoldCache
{
    private IReadOnlyList<StyledLine>? _queue;
    private string? _delta;
    private string? _hint;
    private string? _hintAnsi;
    private int _width = -1;
    private IReadOnlyList<StyledLine> _rows = [];

    /// <summary>Cumulative raw lines folded; the deterministic work counter tests pin.</summary>
    internal int LinesFolded { get; private set; }

    /// <summary>
    /// Reuses the cached rows when nothing changed, otherwise recomposes once.
    /// <paramref name="rawAppended"/> is the raw queued-line count added since the
    /// previous refresh; an unchanged queue reports zero appended rows.
    /// </summary>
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

    /// <summary>
    /// The cold composer: folds the queued lines, then the live delta, else the
    /// hint. Used when no cache is supplied and by the view's queue seam.
    /// </summary>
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

        // TranscriptPanel replaces the snapshot array on every change, so an
        // identical reference means an identical list without walking it.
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

        // The hint only renders when the queue is empty and there is no live
        // delta, so a hint/ansi transition in any other state cannot change the
        // rows and must not force a re-fold.
        var hintAffectsRows = queue.Count == 0 && string.IsNullOrEmpty(delta);
        return _delta == delta
            && (!hintAffectsRows || (_hint == hint && _hintAnsi == hintAnsi));
    }
}
