using System.Globalization;
using System.Text;
using Spectre.Console;

namespace Sancho.Console;

/// <summary>The display rows of one fold plus the display-row span of an appended raw-line suffix.</summary>
internal readonly record struct FoldedRows(IReadOnlyList<StyledLine> Rows, int AppendedRows);

/// <summary>
/// The one place text is wrapped into display rows: plain or styled, at a cell
/// width. It knows nothing of layout, caches or the renderer, so both fold
/// caches and the view can call it without a dependency cycle.
/// </summary>
internal static class TextFold
{
    /// <summary>Folds plain text to `width` cells, preferring spaces but never losing content.</summary>
    internal static IReadOnlyList<string> FoldLines(IEnumerable<string> lines, int width)
    {
        var rows = new List<string>();
        foreach (var line in lines)
            rows.AddRange(Fold(line, width));
        return rows.Count == 0 ? [""] : rows;
    }

    /// <summary>Folds one raw line into its display rows at <paramref name="width"/> cells.</summary>
    internal static IReadOnlyList<string> Fold(string text, int width)
    {
        if (width <= 0)
            return [text];

        var rows = new List<string>();
        foreach (var raw in text.Split('\n'))
        {
            if (raw.Length == 0)
            {
                rows.Add("");
                continue;
            }

            var remaining = raw;
            while (remaining.Length > 0)
            {
                if (remaining.GetCellWidth() <= width)
                {
                    rows.Add(remaining);
                    break;
                }

                var (prefix, remainder) = SplitAtCellWidth(remaining, width);
                if (prefix.Length == 0)
                {
                    prefix = StringInfo.GetNextTextElement(remaining);
                    remainder = remaining[prefix.Length..];
                }

                var lastSpace = prefix.LastIndexOf(' ');
                if (lastSpace > 0)
                {
                    rows.Add(prefix[..lastSpace]);
                    remaining = remaining[(lastSpace + 1)..];
                }
                else
                {
                    rows.Add(prefix);
                    remaining = remainder;
                }
            }
        }

        return rows.Count == 0 ? [""] : rows;
    }

    /// <summary>
    /// Folds one styled line, carrying its SGR prefix onto every display row. A
    /// line with a <see cref="FoldHint"/> folds to exactly one row: the head is
    /// trimmed at a cell/grapheme boundary with a trailing ellipsis and the
    /// protected tail is kept intact. A hinted line that already fits, and any
    /// non-positive width, returns the text unchanged and hint-less.
    /// </summary>
    internal static IReadOnlyList<StyledLine> FoldLine(StyledLine line, int width)
    {
        if (line.Hint is { } hint)
            return [FoldHintedRow(line, hint, width)];

        return Fold(line.Text, width).Select(text => new StyledLine(text, line.Ansi)).ToList();
    }

    private static StyledLine FoldHintedRow(StyledLine line, FoldHint hint, int width)
    {
        if (width <= 0 || line.Text.GetCellWidth() <= width)
            return new StyledLine(line.Text, line.Ansi);

        var tail = hint.Tail;
        var head = line.Text[..^tail.Length];
        var budget = Math.Max(0, width - tail.GetCellWidth() - 1);
        var (prefix, _) = SplitAtCellWidth(head, budget);
        return new StyledLine(prefix.TrimEnd(' ') + "…" + tail, line.Ansi);
    }

    /// <summary>
    /// Folds every styled line once and returns the rows alongside each raw
    /// line's display-row span, so callers can measure a suffix without a second
    /// fold pass.
    /// </summary>
    internal static (IReadOnlyList<StyledLine> Rows, IReadOnlyList<int> Spans) FoldStyledWithSpans(
        IReadOnlyList<StyledLine> lines, int width)
    {
        var rows = new List<StyledLine>();
        var spans = new List<int>(lines.Count);
        foreach (var line in lines)
        {
            var folded = FoldLine(line, width);
            spans.Add(folded.Count);
            rows.AddRange(folded);
        }

        return (rows, spans);
    }

    /// <summary>
    /// Folds every styled line once and measures the display-row span of the last
    /// <paramref name="rawSuffixCount"/> raw lines at the same width. The suffix
    /// count is clamped to the retained lines, so an over-large direct-test count
    /// cannot over-read.
    /// </summary>
    internal static FoldedRows FoldStyledWithSuffix(
        IReadOnlyList<StyledLine> lines, int rawSuffixCount, int width)
    {
        var (rows, spans) = FoldStyledWithSpans(lines, width);
        return new FoldedRows(rows, SpanOfLast(spans, rawSuffixCount));
    }

    /// <summary>
    /// Sums the display-row spans of the last <paramref name="count"/> entries,
    /// clamping the count to the list so an over-large or negative value is safe.
    /// </summary>
    internal static int SpanOfLast(IReadOnlyList<int> spans, int count)
    {
        var start = spans.Count - Math.Clamp(count, 0, spans.Count);
        var total = 0;
        for (var i = start; i < spans.Count; i++)
            total += spans[i];
        return total;
    }

    /// <summary>
    /// Splits <paramref name="text"/> at a cell budget, returning the fitting
    /// prefix and the untouched remainder. Shared by folding and status truncation.
    /// </summary>
    internal static (string Prefix, string Remainder) SplitAtCellWidth(string text, int width)
    {
        var builder = new StringBuilder();
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            var element = (string)enumerator.Current;
            if (builder.Length > 0 && (builder + element).ToString().GetCellWidth() > width)
                break;
            builder.Append(element);
            if (builder.ToString().GetCellWidth() >= width)
                break;
        }

        var prefix = builder.ToString();
        return (prefix, text[prefix.Length..]);
    }

    /// <summary>
    /// Returns the trailing part of <paramref name="text"/> that fits in
    /// <paramref name="width"/> cells, keeping whole text elements. Used to keep
    /// the end of a long draft (and its trailing insertion marker) visible.
    /// </summary>
    internal static string TailAtCellWidth(string text, int width)
    {
        if (width <= 0)
            return "";
        if (text.GetCellWidth() <= width)
            return text;

        // One char is one cell in the ASCII case the app ships for.
        if (text.All(char.IsAscii))
            return text[^width..];

        var starts = StringInfo.ParseCombiningCharacters(text);
        var cells = 0;
        var start = text.Length;
        for (var i = starts.Length - 1; i >= 0; i--)
        {
            var end = i + 1 < starts.Length ? starts[i + 1] : text.Length;
            var elementCells = text[starts[i]..end].GetCellWidth();
            if (cells + elementCells > width)
                break;
            cells += elementCells;
            start = starts[i];
        }

        return text[start..];
    }
}
