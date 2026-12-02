using System.Globalization;
using System.Text;
using Spectre.Console;
using Spectre.Console.Rendering;

namespace Sancho.Console;

/// <summary>One neutral display line: visible text plus an optional raw SGR prefix.</summary>
internal readonly record struct StyledLine(string Text, string? Ansi = null);

/// <summary>
/// The workspace's neutral state. It carries text and optional raw SGR strings,
/// never a <see cref="Display"/> colour or nested type, so the view never
/// reaches back into the facade.
/// </summary>
internal sealed record WorkspaceState(
    IReadOnlyList<StyledLine> Chat,
    IReadOnlyList<StyledLine> Queue,
    string? LiveDelta,
    string? Hint,
    string? HintAnsi,
    string? Status,
    string? StatusAnsi,
    IReadOnlyList<string> Help,
    ScrollViewport ChatViewport,
    ScrollViewport QueueViewport,
    int ChatAppended = 0,
    int ChatTrimmed = 0,
    int QueueAppended = 0,
    int QueueTrimmed = 0);

/// <summary>
/// Composes the Spectre layout (help sidebar, chat, pinned status, queue),
/// folds text to the current widths and renders exactly the requested rows.
/// It is the only type that names Spectre's Layout and Panel.
/// </summary>
internal static class WorkspaceView
{
    private const int MinimumWidth = 80;
    private const int MinimumHeight = 24;

    /// <summary>True when the console can take the interactive alternate-screen UI.</summary>
    internal static bool IsTerminalAnsiCapable()
    {
        if (System.Console.IsOutputRedirected)
            return false;
        if (string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.OrdinalIgnoreCase))
            return false;

        try
        {
            return System.Console.WindowWidth > 0 && System.Console.WindowHeight > 0;
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
        {
            return false;
        }
    }

    /// <summary>
    /// Renders the workspace to exactly <paramref name="height"/> text rows.
    /// The layout is computed from the supplied size, never queried.
    /// </summary>
    internal static IReadOnlyList<string> Render(WorkspaceState state, int width, int height, bool ansi = true)
    {
        if (width < MinimumWidth || height < MinimumHeight)
            return TooSmallNotice(width, height);

        var sidebarWidth = width / 4;
        var rightWidth = width - sidebarWidth;
        var contentWidth = Math.Max(0, rightWidth - 2);

        var helpRows = FoldLines(state.Help, Math.Max(0, sidebarWidth - 2));
        if (helpRows.Count + 2 > height)
            return TooSmallNotice(width, height);

        var queueRows = ComposeQueueRows(state.Queue, state.LiveDelta, state.Hint, state.HintAnsi, contentWidth);
        var queueContentRows = QueueContentRows(height, queueRows.Count);
        var queueRegionRows = queueContentRows + 2;
        var chatContentRows = height - 1 - queueRegionRows - 2;
        if (chatContentRows < 4)
            return TooSmallNotice(width, height);

        var chatRows = FoldStyled(state.Chat, contentWidth);

        state.ChatViewport.Sync(
            chatRows.Count, chatContentRows, state.ChatAppended, state.ChatTrimmed);
        state.QueueViewport.Sync(
            queueRows.Count, queueContentRows, state.QueueAppended, state.QueueTrimmed);

        var chatWindow = state.ChatViewport.Resolve(chatRows, chatContentRows, () => new StyledLine(""));
        var queueWindow = state.QueueViewport.Resolve(queueRows, queueContentRows, () => new StyledLine(""));

        var sidebar = PanelFor(helpRows.Select(line => new StyledLine(line)));
        var chat = PanelFor(chatWindow);
        var status = ParagraphFor([new StyledLine(" " + (state.Status ?? ""), state.StatusAnsi)], crop: true);
        var queue = PanelFor(queueWindow);

        var right = new Layout("right").Size(rightWidth).SplitRows(
            new Layout("chat").Size(chatContentRows + 2).Update(chat),
            new Layout("status").Size(1).Update(status),
            new Layout("queue").Size(queueRegionRows).Update(queue));
        var left = new Layout("left").Size(sidebarWidth).Update(sidebar);
        var root = new Layout("root").SplitColumns(left, right);

        return RenderToRows(root, width, height, ansi);
    }

    /// <summary>
    /// The queue rows the panel shows: queued utterances in arrival order, then
    /// the live delta, else the idle/activity hint. The live panel and the
    /// legacy <c>ComposeContent</c> seam both use this one composer.
    /// </summary>
    internal static IReadOnlyList<StyledLine> ComposeQueueRows(
        IReadOnlyList<StyledLine> queued,
        string? currentDelta,
        string? hint,
        string? hintAnsi,
        int width)
    {
        var rows = new List<StyledLine>();
        foreach (var line in queued)
            rows.AddRange(FoldLine(new StyledLine($"  ⏳ {line.Text}", line.Ansi), width));

        if (!string.IsNullOrEmpty(currentDelta))
            rows.AddRange(FoldLine(new StyledLine($"  ▶ {currentDelta}"), width));
        else if (rows.Count == 0 && !string.IsNullOrEmpty(hint))
            rows.AddRange(FoldLine(new StyledLine($"  {hint}", hintAnsi), width));

        return rows;
    }

    /// <summary>The queue panel grows from three content rows to the cap, then scrolls.</summary>
    internal static int QueueContentRows(int height, int rowCount)
        => Math.Clamp(rowCount, 3, QueueMaxContentRows(height));

    /// <summary>The queue cap that still leaves the chat at least four content rows.</summary>
    internal static int QueueMaxContentRows(int height)
        => Math.Min(8, Math.Max(3, height - 1 - 2 - 4 - 2));

    /// <summary>Folds plain text to `width` cells, preferring spaces but never losing content.</summary>
    internal static IReadOnlyList<string> FoldLines(IEnumerable<string> lines, int width)
    {
        var rows = new List<string>();
        foreach (var line in lines)
            rows.AddRange(Fold(line, width));
        return rows.Count == 0 ? [""] : rows;
    }

    private static IReadOnlyList<StyledLine> FoldStyled(IEnumerable<StyledLine> lines, int width)
    {
        var rows = new List<StyledLine>();
        foreach (var line in lines)
            rows.AddRange(FoldLine(line, width));
        return rows;
    }

    private static IReadOnlyList<StyledLine> FoldLine(StyledLine line, int width)
        => Fold(line.Text, width).Select(text => new StyledLine(text, line.Ansi)).ToList();

    private static IReadOnlyList<string> Fold(string text, int width)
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

    private static (string Prefix, string Remainder) SplitAtCellWidth(string text, int width)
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

    private static Panel PanelFor(IEnumerable<StyledLine> rows)
        => new(ParagraphFor(rows, crop: false))
        {
            Expand = true,
            Padding = new Padding(0, 0, 0, 0),
            UseSafeBorder = true,
        };

    private static Paragraph ParagraphFor(IEnumerable<StyledLine> rows, bool crop)
    {
        var paragraph = new Paragraph
        {
            Justification = Justify.Left,
            Overflow = crop ? Overflow.Crop : Overflow.Fold,
        };

        var first = true;
        foreach (var row in rows)
        {
            if (!first)
                paragraph.Append("\n");
            first = false;

            var text = row.Ansi is null ? row.Text : $"{row.Ansi}{row.Text}\e[0m";
            foreach (var run in StyledText.Parse(text))
                paragraph.Append(run.Text, run.Style);
        }

        return paragraph;
    }

    private static IReadOnlyList<string> RenderToRows(IRenderable renderable, int width, int height, bool ansi)
    {
        using var writer = new StringWriter();
        var console = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = ansi ? AnsiSupport.Yes : AnsiSupport.No,
            ColorSystem = ansi ? ColorSystemSupport.EightBit : ColorSystemSupport.NoColors,
            Interactive = InteractionSupport.No,
            Out = new AnsiConsoleOutput(writer),
        });
        console.Profile.Width = width;
        console.Profile.Height = height;
        console.Profile.Capabilities.Unicode = true;
        console.Write(renderable);

        var lines = writer.ToString().Replace("\r", "").Split('\n').ToList();
        if (lines.Count > 0 && lines[^1].Length == 0)
            lines.RemoveAt(lines.Count - 1);

        while (lines.Count < height)
            lines.Add("");
        if (lines.Count > height)
            lines.RemoveRange(height, lines.Count - height);

        return lines.Select(line => PadToCells(line, width)).ToList();
    }

    private static IReadOnlyList<string> TooSmallNotice(int width, int height)
    {
        if (width <= 0 || height <= 0)
            return [];

        var rows = new List<string>(height);
        for (var i = 0; i < height; i++)
            rows.Add(new string(' ', width));

        const string notice = "Terminal too small — please resize";
        if (notice.GetCellWidth() <= width)
        {
            var row = height / 2;
            var pad = (width - notice.GetCellWidth()) / 2;
            rows[row] = new string(' ', pad) + notice + new string(' ', width - pad - notice.Length);
        }

        return rows;
    }

    private static string PadToCells(string row, int width)
    {
        var visible = StripAnsi(row);
        var cells = visible.GetCellWidth();
        if (cells >= width)
            return row;
        return row + new string(' ', width - cells);
    }

    private static string StripAnsi(string text)
    {
        if (text.IndexOf('\e') < 0)
            return text;

        var plain = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\e' && i + 1 < text.Length && text[i + 1] == '[')
            {
                var end = text.IndexOf('m', i + 2);
                if (end < 0)
                    break;
                i = end;
                continue;
            }

            plain.Append(text[i]);
        }

        return plain.ToString();
    }
}
