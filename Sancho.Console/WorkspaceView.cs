using Spectre.Console;
using Spectre.Console.Rendering;

namespace Sancho.Console;

/// <summary>
/// The workspace's neutral state. It carries text and optional raw SGR strings,
/// never a <see cref="Display"/> colour or nested type, so the view never
/// reaches back into the facade. The optional caches are display-owned: when
/// absent the view folds cold and still measures the same folded anchor.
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
    int QueueTrimmed = 0,
    ChatFoldCache? ChatFold = null,
    QueueFoldCache? QueueFold = null,
    string Draft = "",
    bool InputAvailable = true,
    IReadOnlyList<StyledLine>? Roster = null,
    bool ShowRoster = false,
    ScrollViewport? AgentsViewport = null,
    ScrollViewport? HelpViewport = null,
    AgentCreationDialog? CreationDialog = null,
    SessionRenameDialog? RenameDialog = null);

/// <summary>
/// Composes the Spectre layout (help sidebar, chat, pinned status, queue),
/// folds text to the current widths and renders exactly the requested rows.
/// It is the only type that names Spectre's Layout and Panel.
/// </summary>
internal static class WorkspaceView
{
    private const int MinimumWidth = 80;
    private const int MinimumHeight = 24;

    // The right column reserves the status line plus the input panel's two
    // borders and one content row; both are fixed chrome, not scrollable panes.
    internal const int InputPanelRows = 3;
    private const int PinnedRowCount = 1 + InputPanelRows;

    private const string DimAnsi = "\e[2m";

    private const string OlderHiddenCue = "▲ more above";
    private const string NewerHiddenCue = "▼ more below";
    private const int CueGap = 2;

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
    internal static IReadOnlyList<string> Render(
        WorkspaceState state, int width, int height, bool ansi = true)
        => Render(state, width, height, ansi, out _);

    /// <summary>
    /// Renders the workspace and reports whether a valid frame consumed the
    /// fold inputs, so the display only clears its append/trim counters after a
    /// frame that actually refreshed the caches. A too-small frame reports false
    /// and leaves the counters intact for the next real frame.
    /// </summary>
    internal static IReadOnlyList<string> Render(
        WorkspaceState state, int width, int height, bool ansi, out bool cachesRefreshed)
    {
        cachesRefreshed = false;
        if (width < MinimumWidth || height < MinimumHeight)
            return TooSmallNotice(width, height);

        if (state.CreationDialog is { } dialog)
            return RenderCreationDialog(dialog, width, height, ansi);
        if (state.RenameDialog is { } renameDialog)
            return RenderRenameDialog(renameDialog, width, height, ansi);

        var sidebarWidth = width / 4;
        var rightWidth = width - sidebarWidth;
        var contentWidth = Math.Max(0, rightWidth - 2);

        var sidebarInterior = Math.Max(0, sidebarWidth - 2);
        var roster = state.Roster ?? [];
        var showRoster = state.ShowRoster || roster.Count > 0;
        IReadOnlyList<StyledLine> sidebarRows;
        IRenderable sidebar;
        if (!showRoster)
        {
            // No roster: today's full-height Help, with its fit gate.
            var helpRows = TextFold.FoldLines(state.Help, sidebarInterior);
            if (helpRows.Count + 2 > height)
                return TooSmallNotice(width, height);
            sidebarRows = helpRows.Select(line => new StyledLine(line)).ToArray();
            sidebar = PanelFor(sidebarRows);
        }
        else
        {
            var agentsHeight = height - height / 3;
            var helpHeight = height / 3;
            var agentsContentRows = agentsHeight - 2;
            var helpContentRows = helpHeight - 2;
            if (agentsContentRows < 1 || helpContentRows < 1)
                return TooSmallNotice(width, height);

            var rosterRows = roster
                .SelectMany(line => TextFold.FoldLine(line, sidebarInterior))
                .ToList();
            rosterRows.AddRange(TextFold.FoldLine(
                new StyledLine("  + New Agent", DimAnsi),
                sidebarInterior));
            var helpRows = TextFold.FoldLines(state.Help, sidebarInterior)
                .Select(line => new StyledLine(line)).ToArray();
            var agentsViewport = state.AgentsViewport ?? new ScrollViewport();
            var helpViewport = state.HelpViewport ?? new ScrollViewport();
            agentsViewport.Sync(rosterRows.Count, agentsContentRows, appended: 0, trimmed: 0);
            helpViewport.Sync(helpRows.Length, helpContentRows, appended: 0, trimmed: 0);
            var selectedRow = rosterRows.FindIndex(row => row.Text.StartsWith("▸", StringComparison.Ordinal));
            if (selectedRow >= 0)
                agentsViewport.Reveal(selectedRow);
            var visibleAgents = agentsViewport.Resolve(rosterRows, agentsContentRows, () => new StyledLine(""));
            var visibleHelp = helpViewport.Resolve(helpRows, helpContentRows, () => new StyledLine(""));
            var agentsPanel = PanelFor(visibleAgents);
            agentsPanel.Header = new PanelHeader("Agents", Justify.Left);
            var helpPanel = PanelFor(visibleHelp);
            helpPanel.Header = new PanelHeader("Help", Justify.Left);

            sidebar = new Layout("roster-sidebar").Size(sidebarWidth).SplitRows(
                new Layout("agents").Size(agentsHeight).Update(agentsPanel),
                new Layout("help").Size(helpHeight).Update(helpPanel));
        }

        var queueFold = state.QueueFold is not null
            ? state.QueueFold.Refresh(
                state.Queue, state.LiveDelta, state.Hint, state.HintAnsi, contentWidth, state.QueueAppended)
            : QueueFoldCache.Compose(
                state.Queue, state.LiveDelta, state.Hint, state.HintAnsi, contentWidth, state.QueueAppended);

        var queueContentRows = QueueContentRows(height, queueFold.Rows.Count);
        var queueRegionRows = queueContentRows + 2;
        // Chat, status, queue, input, top to bottom: the pinned rows sit
        // outside the queue region and the chat's two borders.
        var chatContentRows = height - PinnedRowCount - queueRegionRows - 2;
        if (chatContentRows < 4)
            return TooSmallNotice(width, height);

        var chatFold = state.ChatFold is not null
            ? state.ChatFold.Refresh(state.Chat, contentWidth, state.ChatAppended)
            : TextFold.FoldStyledWithSuffix(state.Chat, state.ChatAppended, contentWidth);

        cachesRefreshed = true;

        // Sync ignores trimmed; the counters may span a skipped frame, which is
        // harmless because the caches record trims themselves.
        state.ChatViewport.Sync(
            chatFold.Rows.Count, chatContentRows, chatFold.AppendedRows, state.ChatTrimmed);
        state.QueueViewport.Sync(
            queueFold.Rows.Count, queueContentRows, queueFold.AppendedRows, state.QueueTrimmed);

        var chatWindow = state.ChatViewport.Resolve(chatFold.Rows, chatContentRows, () => new StyledLine(""));
        var queueWindow = state.QueueViewport.Resolve(queueFold.Rows, queueContentRows, () => new StyledLine(""));

        var chat = PanelFor(chatWindow);
        var status = StatusRowFor(state, rightWidth);
        var queue = PanelFor(queueWindow);
        var input = PanelFor([InputRowFor(state, contentWidth)]);

        var right = new Layout("right").Size(rightWidth).SplitRows(
            new Layout("chat").Size(chatContentRows + 2).Update(chat),
            new Layout("status").Size(1).Update(status),
            new Layout("queue").Size(queueRegionRows).Update(queue),
            new Layout("input").Size(InputPanelRows).Update(input));
        var left = new Layout("left").Size(sidebarWidth).Update(sidebar);
        var root = new Layout("root").SplitColumns(left, right);

        return RenderToRows(root, width, height, ansi);
    }

    private static IReadOnlyList<string> RenderCreationDialog(
        AgentCreationDialog dialog, int width, int height, bool ansi)
    {
        if (!Enum.IsDefined(dialog.Stage))
            throw new InvalidOperationException($"Unknown creation stage value: {(int)dialog.Stage}.");

        var lines = new List<StyledLine>();
        IRenderable? directoryTree = null;
        var directoryChildRowCount = 0;
        var directoryFixedRows = 0;
        var directoryHeaderLineCount = 0;
        if (dialog.Stage == AgentCreationStage.Backend)
        {
            lines.Add(new StyledLine("Choose an installed backend"));
            for (var index = 0; index < dialog.Backends.Count; index++)
            {
                var marker = dialog.SelectedIndex == index ? "▸ " : "  ";
                lines.Add(new StyledLine(marker + dialog.Backends[index],
                    dialog.SelectedIndex == index ? "\e[7m" : null));
            }
        }
        else if (dialog.Stage == AgentCreationStage.Permission)
        {
            lines.Add(new StyledLine("Backend: " + dialog.SelectedBackend));
            lines.Add(new StyledLine("Permission mode (Up/Down to select):"));
            for (var index = 0; index < dialog.PermissionChoices.Count; index++)
            {
                var choice = dialog.PermissionChoices[index];
                var marker = dialog.SelectedIndex == index ? "▸ " : "  ";
                lines.Add(new StyledLine(marker + choice.Label,
                    dialog.SelectedIndex == index ? "\e[7m" : null));
            }

            lines.Add(new StyledLine("Additional raw argv token: " + dialog.RawArgumentBuffer));
            if (dialog.AdditionalArguments.Count > 0)
                lines.Add(new StyledLine("Added tokens: " + string.Join(" | ", dialog.AdditionalArguments)));
            lines.Add(new StyledLine("Raw tokens are appended last and may override this permission choice."));
            lines.Add(new StyledLine("One Enter adds the token; Backspace with an empty field removes the last token.", DimAnsi));
        }
        else
        {
            lines.Add(new StyledLine(dialog.NotesMode ? "Mode: notes" : "Backend: " + dialog.SelectedBackend));
            lines.Add(new StyledLine("Directory: " + dialog.CurrentDirectory));
            if (!dialog.NotesMode)
            {
                lines.Add(new StyledLine("Permission: " + dialog.PermissionLabel));
                lines.Add(new StyledLine("Additional argv: " + (dialog.AdditionalArguments.Count == 0
                    ? "(none)"
                    : string.Join(" | ", dialog.AdditionalArguments))));
                lines.Add(new StyledLine("Raw argv is appended last and may override the permission choice."));
                lines.Add(new StyledLine(dialog.MeetingModeAvailable
                    ? $"Meeting mode: [{(dialog.MeetingMode ? "x" : " ")}] (Space to toggle Others audio)"
                    : $"Meeting mode: [ ] ({dialog.MeetingModeUnavailableHint})"));
            }
            var rootLabel = dialog.DirectoryRows[0].Available
                ? "Use this directory"
                : "Use this directory (already assigned)";
            var root = new Tree(SelectedDirectoryLabel(rootLabel, dialog.SelectedIndex == 0));
            var panelHeightLimit = Math.Max(0, height - 4);
            var contentWidth = Math.Max(1, Math.Min(width - 8, 68));
            var directoryInstructions = dialog.MeetingModeAvailable
                ? "Up/Down move | Right enter | Left back | Space toggle meeting | Enter select | Esc cancel"
                : "Up/Down move | Right enter | Left back | Enter select | Esc cancel";
            var instructionRows = TextRowHeight(directoryInstructions, contentWidth);
            var errorRows = dialog.Error is { Length: > 0 } directoryError
                ? TextRowHeight(directoryError, contentWidth)
                : 0;
            directoryFixedRows = lines.Sum(line => TextRowHeight(line.Text, contentWidth))
                + instructionRows + errorRows + 2;
            directoryHeaderLineCount = lines.Count;
            var childRowBudget = Math.Max(0, panelHeightLimit - directoryFixedRows - 1);
            var childCount = dialog.DirectoryRows.Count - 1;
            var visibleChildren = VisibleDirectoryChildren(
                dialog.DirectoryRows, dialog.SelectedIndex - 1, childRowBudget, contentWidth);
            foreach (var childIndex in visibleChildren)
            {
                var index = childIndex + 1;
                var row = dialog.DirectoryRows[index];
                root.AddNode(SelectedDirectoryLabel(row.Label, dialog.SelectedIndex == index));
                directoryChildRowCount += DirectoryRowHeight(row.Label, contentWidth);
            }
            directoryTree = root;
        }

        if (dialog.Error is { Length: > 0 } error)
            lines.Add(new StyledLine(error, "\e[33m"));
        lines.Add(new StyledLine(dialog.Stage == AgentCreationStage.Directory
            ? dialog.MeetingModeAvailable
                ? "Up/Down move | Right enter | Left back | Space toggle meeting | Enter select | Esc cancel"
                : "Up/Down move | Right enter | Left back | Enter select | Esc cancel"
            : dialog.Stage == AgentCreationStage.Permission
                ? "Type one argv token · Enter adds; empty Enter continues · Esc cancel"
                : "↑/↓ move · Enter select · Esc cancel", DimAnsi));

        var widest = lines.Max(line => line.Text.GetCellWidth());
        if (dialog.Stage == AgentCreationStage.Directory)
            widest = Math.Max(widest, dialog.DirectoryRows.Max(row => row.Label.GetCellWidth() + 5));
        var panelWidth = Math.Min(width - 4, Math.Clamp(widest + 4, 42, 72));
        Panel panel;
        int panelHeight;
        if (directoryTree is null)
        {
            panel = PanelFor(lines);
            panelHeight = Math.Min(height - 4, Math.Max(8, lines.Count + 4));
        }
        else
        {
            var contentRows = lines.Take(directoryHeaderLineCount)
                .Select(line => (IRenderable)new Markup(Markup.Escape(line.Text)))
                .ToList();
            contentRows.Add(directoryTree!);
            if (dialog.Error is { Length: > 0 } directoryError)
                contentRows.Add(new Markup("[yellow]" + Markup.Escape(directoryError) + "[/]"));
            contentRows.Add(new Markup("[dim]" + Markup.Escape(lines[^1].Text) + "[/]"));
            panel = new Panel(new Rows(contentRows));
            panelHeight = Math.Min(height - 4, Math.Max(8,
                directoryFixedRows + 1 + directoryChildRowCount));
        }
#pragma warning disable CS8524 // Undefined enum values are rejected above; CS8509 still catches new named stages.
        var title = dialog.Stage switch
        {
            AgentCreationStage.Backend => "New Agent · Backend",
            AgentCreationStage.Permission => "New Agent · Permissions",
            AgentCreationStage.Directory => "New Agent · Directory",
        };
#pragma warning restore CS8524

        panel.Header = new PanelHeader(
            title,
            Justify.Left);
        panel.BorderStyle = new Style(Color.Cyan);
        var panelRows = RenderToRows(panel, panelWidth, panelHeight, ansi);
        var top = Math.Max(0, (height - panelRows.Count) / 2);
        var left = Math.Max(0, (width - panelWidth) / 2);
        var frame = Enumerable.Repeat(new string(' ', width), height).ToArray();
        for (var index = 0; index < panelRows.Count && top + index < frame.Length; index++)
        {
            var row = panelRows[index];
            var plain = StyledText.ToPlain(row);
            var cells = plain.GetCellWidth();
            if (cells > panelWidth)
            {
                var highlighted = row.Contains("\e[7m", StringComparison.Ordinal);
                var folded = TextFold.FoldLine(new StyledLine(plain), panelWidth)[0].Text;
                row = highlighted ? "\e[7m" + folded + "\e[0m" : folded;
            }
            frame[top + index] = new string(' ', left) + row;
        }

        return frame;
    }

    private static IReadOnlyList<string> RenderRenameDialog(
        SessionRenameDialog dialog, int width, int height, bool ansi)
    {
        var lines = new List<StyledLine>
        {
            new("Rename the selected session"),
            new("Current: " + dialog.CurrentName),
            new("New name: " + dialog.Buffer),
        };
        if (dialog.Error is { Length: > 0 } error)
            lines.Add(new StyledLine(error, "\e[33m"));
        lines.Add(new StyledLine("Enter save | Esc cancel", DimAnsi));

        var widest = lines.Max(line => line.Text.GetCellWidth());
        var panelWidth = Math.Min(width - 4, Math.Clamp(widest + 4, 42, 72));
        var panel = PanelFor(lines);
        panel.Header = new PanelHeader("Rename Session", Justify.Left);
        panel.BorderStyle = new Style(Color.Cyan);
        var panelRows = RenderToRows(panel, panelWidth, Math.Min(height - 4, Math.Max(8, lines.Count + 4)), ansi);
        var top = Math.Max(0, (height - panelRows.Count) / 2);
        var left = Math.Max(0, (width - panelWidth) / 2);
        var frame = Enumerable.Repeat(new string(' ', width), height).ToArray();
        for (var index = 0; index < panelRows.Count && top + index < frame.Length; index++)
            frame[top + index] = new string(' ', left) + panelRows[index];

        return frame;
    }

    private static string SelectedDirectoryLabel(string label, bool selected)
    {
        var escaped = Markup.Escape((selected ? "▸ " : "  ") + label);
        return selected ? "[reverse]" + escaped + "[/]" : escaped;
    }

    private static int DirectoryRowHeight(string label, int contentWidth)
        => Math.Max(1, (label.GetCellWidth() + 5 + contentWidth - 1) / contentWidth);

    private static int TextRowHeight(string text, int contentWidth)
        => Math.Max(1, (text.GetCellWidth() + contentWidth - 1) / contentWidth);

    private static IReadOnlyList<int> VisibleDirectoryChildren(
        IReadOnlyList<AgentCreationDirectoryRow> rows,
        int selectedChildIndex,
        int rowBudget,
        int contentWidth)
    {
        var childCount = rows.Count - 1;
        if (childCount <= 0 || rowBudget <= 0)
            return [];

        var selected = Math.Clamp(selectedChildIndex, 0, childCount - 1);
        var start = selected;
        var end = selected + 1;
        var usedRows = DirectoryRowHeight(rows[selected + 1].Label, contentWidth);
        while (usedRows <= rowBudget)
        {
            var added = false;
            if (end < childCount)
            {
                var nextRows = DirectoryRowHeight(rows[end + 1].Label, contentWidth);
                if (usedRows + nextRows <= rowBudget)
                {
                    usedRows += nextRows;
                    end++;
                    added = true;
                }
            }
            if (start > 0)
            {
                var previousRows = DirectoryRowHeight(rows[start].Label, contentWidth);
                if (usedRows + previousRows <= rowBudget)
                {
                    usedRows += previousRows;
                    start--;
                    added = true;
                }
            }
            if (!added)
                break;
        }

        return Enumerable.Range(start, end - start).ToArray();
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
        => QueueFoldCache.Compose(queued, currentDelta, hint, hintAnsi, width, rawAppended: 0).Rows;

    /// <summary>The queue panel grows from three content rows to the cap, then scrolls.</summary>
    internal static int QueueContentRows(int height, int rowCount)
        => Math.Clamp(rowCount, 3, QueueMaxContentRows(height));

    /// <summary>The queue cap that still leaves the chat at least four content rows.</summary>
    internal static int QueueMaxContentRows(int height)
        => Math.Min(8, Math.Max(3, height - PinnedRowCount - 2 - 4 - 2));

    /// <summary>Folds plain text to `width` cells, preferring spaces but never losing content.</summary>
    internal static IReadOnlyList<string> FoldLines(IEnumerable<string> lines, int width)
        => TextFold.FoldLines(lines, width);

    private static Panel PanelFor(IEnumerable<StyledLine> rows)
        => new(ParagraphFor(rows))
        {
            Expand = true,
            Padding = new Padding(0, 0, 0, 0),
            UseSafeBorder = true,
        };

    private static Paragraph ParagraphFor(IEnumerable<StyledLine> rows)
    {
        var paragraph = new Paragraph
        {
            Justification = Justify.Left,
            Overflow = Overflow.Fold,
        };

        var first = true;
        foreach (var row in rows)
        {
            if (!first)
                paragraph.Append("\n");
            first = false;

            AppendStyledLine(paragraph, row);
        }

        return paragraph;
    }

    private static Paragraph RunsParagraph(IEnumerable<StyledText.Run> runs)
    {
        var paragraph = new Paragraph
        {
            Justification = Justify.Left,
            Overflow = Overflow.Crop,
        };

        foreach (var run in runs)
            paragraph.Append(run.Text, run.Style);

        return paragraph;
    }

    private static void AppendStyledLine(Paragraph paragraph, StyledLine line)
    {
        foreach (var run in StyledText.Parse(RawText(line)))
            paragraph.Append(run.Text, run.Style);
    }

    private static string RawText(StyledLine line)
        => line.Ansi is null ? line.Text : $"{line.Ansi}{line.Text}\e[0m";

    /// <summary>
    /// Builds the input panel's single content row: a dim placeholder when empty,
    /// a dim unavailable notice when commits cannot be delivered, and otherwise
    /// the draft tail with a trailing insertion marker so the marker is always
    /// visible. The tail is sized to the panel interior so it never collides
    /// with the border.
    /// </summary>
    private static StyledLine InputRowFor(WorkspaceState state, int interiorWidth)
    {
        if (!state.InputAvailable)
            return new StyledLine(" ⏸ input unavailable", DimAnsi);
        if (state.Draft.Length == 0)
            return new StyledLine(" ❯ Type a message…", DimAnsi);

        const string prefix = " ❯ ";
        const string marker = "▌";
        var budget = Math.Max(0, interiorWidth - prefix.GetCellWidth() - marker.GetCellWidth());
        return new StyledLine(prefix + TextFold.TailAtCellWidth(state.Draft, budget) + marker);
    }

    /// <summary>
    /// Builds the single pinned status row: the status text on the left and, when
    /// the chat window hides rows, a dim cue flush right. The row stays one row and
    /// exactly <paramref name="width"/> cells, so the layout arithmetic is unchanged.
    /// </summary>
    private static Paragraph StatusRowFor(WorkspaceState state, int width)
        => RunsParagraph(
            ComposeStatusRow(
                new StyledLine(" " + (state.Status ?? ""), state.StatusAnsi),
                state.ChatViewport.HasOlderHidden,
                state.ChatViewport.HasNewerHidden,
                width));

    /// <summary>
    /// Composes the status text plus the scroll cue into one row of at most
    /// <paramref name="width"/> cells. With no hidden rows the status runs are
    /// returned untouched, so the row is identical to the pre-cue output. When a
    /// cue is present the status truncates on its right, the row pads to the full
    /// width with a gap before the cue, and the cue is never cut.
    /// </summary>
    internal static IReadOnlyList<StyledText.Run> ComposeStatusRow(
        StyledLine status, bool olderHidden, bool newerHidden, int width)
    {
        var statusRuns = StyledText.Parse(RawText(status));
        if (width <= 0)
            return statusRuns;

        var cue = HiddenRowsCue(olderHidden, newerHidden);
        var cueCells = cue.GetCellWidth();
        if (cueCells == 0)
            return statusRuns;

        var kept = TruncateRuns(statusRuns, Math.Max(0, width - CueGap - cueCells));
        var keptCells = kept.Sum(run => run.Text.GetCellWidth());

        var runs = new List<StyledText.Run>(kept);
        var pad = Math.Max(0, width - cueCells - keptCells);
        if (pad > 0)
            runs.Add(new StyledText.Run(new string(' ', pad), Style.Plain));
        runs.Add(new StyledText.Run(cue, new Style(decoration: Decoration.Dim)));
        return runs;
    }

    private static string HiddenRowsCue(bool olderHidden, bool newerHidden)
    {
        if (olderHidden && newerHidden)
            return OlderHiddenCue + new string(' ', CueGap) + NewerHiddenCue;
        if (olderHidden)
            return OlderHiddenCue;
        return newerHidden ? NewerHiddenCue : "";
    }

    /// <summary>
    /// Keeps whole runs while they fit and cuts the last one at the cell budget.
    /// Runs are ANSI-free, so an escape sequence is never split.
    /// </summary>
    private static IReadOnlyList<StyledText.Run> TruncateRuns(
        IReadOnlyList<StyledText.Run> runs, int maxCells)
    {
        var kept = new List<StyledText.Run>();
        var cells = 0;
        foreach (var run in runs)
        {
            var runCells = run.Text.GetCellWidth();
            if (cells + runCells <= maxCells)
            {
                kept.Add(run);
                cells += runCells;
                continue;
            }

            var remaining = maxCells - cells;
            if (remaining > 0)
            {
                var (prefix, _) = TextFold.SplitAtCellWidth(run.Text, remaining);
                if (prefix.Length > 0)
                    kept.Add(run with { Text = prefix });
            }

            break;
        }

        return kept;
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
        var visible = StyledText.ToPlain(row);
        var cells = visible.GetCellWidth();
        if (cells >= width)
            return row;
        return row + new string(' ', width - cells);
    }
}
