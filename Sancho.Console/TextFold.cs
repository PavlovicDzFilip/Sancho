using System.Globalization;
using System.Text;
using Spectre.Console;

namespace Sancho.Console;

internal readonly record struct FoldedRows(IReadOnlyList<StyledLine> Rows, int AppendedRows);

internal static class TextFold
{
    internal static IReadOnlyList<string> FoldLines(IEnumerable<string> lines, int width)
    {
        var rows = new List<string>();
        foreach (var line in lines)
            rows.AddRange(Fold(line, width));
        return rows.Count == 0 ? [""] : rows;
    }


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


    internal static FoldedRows FoldStyledWithSuffix(
        IReadOnlyList<StyledLine> lines, int rawSuffixCount, int width)
    {
        var (rows, spans) = FoldStyledWithSpans(lines, width);
        return new FoldedRows(rows, SpanOfLast(spans, rawSuffixCount));
    }


    internal static int SpanOfLast(IReadOnlyList<int> spans, int count)
    {
        var start = spans.Count - Math.Clamp(count, 0, spans.Count);
        var total = 0;
        for (var i = start; i < spans.Count; i++)
            total += spans[i];
        return total;
    }


    internal static (string Prefix, string Remainder) SplitAtCellWidth(string text, int width)
    {
        var builder = new StringBuilder();
        var enumerator = StringInfo.GetTextElementEnumerator(text);
        while (enumerator.MoveNext())
        {
            var element = (string)enumerator.Current;
            if (builder.Length > 0 && (builder + element).GetCellWidth() > width)
                break;
            builder.Append(element);
            if (builder.ToString().GetCellWidth() >= width)
                break;
        }

        var prefix = builder.ToString();
        return (prefix, text[prefix.Length..]);
    }


    internal static string TailAtCellWidth(string text, int width)
    {
        if (width <= 0)
            return "";
        if (text.GetCellWidth() <= width)
            return text;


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