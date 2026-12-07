using Sancho.Console;
using Sancho.Console.Cli;
using Spectre.Console;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The workspace layout as the user sees it: a full-height help sidebar at a
/// quarter of the width, a scrollable chat above a pinned status row and a
/// growing-then-scrolling queue. Rendered headlessly from a supplied size.
/// </summary>
public class WorkspaceViewTests
{
    private const int Width = 80;
    private const int Height = 24;

    private static IReadOnlyList<string> Render(
        WorkspaceState state, int width = Width, int height = Height, bool ansi = false)
        => WorkspaceView.Render(state, width, height, ansi);

    private static WorkspaceState State(
        IReadOnlyList<StyledLine>? chat = null,
        IReadOnlyList<StyledLine>? queue = null,
        string? liveDelta = null,
        string? hint = null,
        string? hintAnsi = null,
        string? status = null,
        string? statusAnsi = null,
        IReadOnlyList<string>? help = null,
        ScrollViewport? chatViewport = null,
        ScrollViewport? queueViewport = null,
        int chatAppended = 0,
        int chatTrimmed = 0,
        int queueAppended = 0,
        int queueTrimmed = 0,
        string draft = "",
        bool inputAvailable = true,
        IReadOnlyList<StyledLine>? roster = null,
        ScrollViewport? agentsViewport = null,
        ScrollViewport? helpViewport = null)
        => new(
            chat ?? [],
            queue ?? [],
            liveDelta,
            hint,
            hintAnsi,
            status,
            statusAnsi,
            help ?? ["Sancho"],
            chatViewport ?? new ScrollViewport(),
            queueViewport ?? new ScrollViewport(),
            chatAppended,
            chatTrimmed,
            queueAppended,
            queueTrimmed,
            Draft: draft,
            InputAvailable: inputAvailable,
            Roster: roster,
            AgentsViewport: agentsViewport,
            HelpViewport: helpViewport);

    [Fact]
    public void AgentCreationDialogRendersAsCenteredModalAndSwitchesToDirectoryStage()
    {
        var dialog = new AgentCreationDialog(
            ["codex"], "codex", Directory.GetCurrentDirectory(), []);
        var backendRows = Render(State() with { CreationDialog = dialog });
        Assert.Equal(Height, backendRows.Count);
        Assert.Contains("New Agent", string.Join('\n', backendRows));
        Assert.Contains("codex", string.Join('\n', backendRows));
        Assert.Contains("↑/↓ move · Enter select · Esc cancel", string.Join('\n', backendRows));

        dialog.Confirm();
        var directoryRows = Render(State() with { CreationDialog = dialog });
        Assert.Contains("Directory", string.Join('\n', directoryRows));
        Assert.Contains("Use this directory", string.Join('\n', directoryRows));
        Assert.Contains("Esc cancel", string.Join('\n', directoryRows));
    }

    [Fact]
    public void SessionRenameDialogRendersNameValidationAndControls()
    {
        var dialog = new SessionRenameDialog("Current session");
        Assert.False(dialog.TryValidate(["current SESSION"], out _));

        var rows = Render(State() with { RenameDialog = dialog });
        var frame = string.Join('\n', rows);

        Assert.Equal(Height, rows.Count);
        Assert.Contains("Rename Session", frame);
        Assert.Contains("Current: Current session", frame);
        Assert.Contains("New name: Current session", frame);
        Assert.Contains("already exists", frame);
        Assert.Contains("Enter save | Esc cancel", frame);
        Assert.DoesNotContain("New Agent ·", frame);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    [InlineData(24)]
    public void DirectoryPickerKeepsSelectedChildVisibleWhileScrolling(int selectedChild)
    {
        var dialog = DirectoryDialog(30);
        dialog.MoveSelection(selectedChild + 1);

        var rows = Render(State() with { CreationDialog = dialog });
        var frame = string.Join('\n', rows);

        Assert.Equal(Height, rows.Count);
        Assert.Contains($"▸ folder-{selectedChild:D2}", frame);
        Assert.Contains("Right enter", frame);
        Assert.Contains("Esc cancel", frame);
        Assert.True(frame.Split("folder-", StringSplitOptions.None).Length - 1 >= 14);
    }

    [Fact]
    public void DirectoryPickerShowsAnAnsiHighlightAndPreservesMarkerOnLongLabel()
    {
        var dialog = DirectoryDialog(1, new string('x', 100));
        dialog.MoveSelection(1);

        var ansiRows = Render(State() with { CreationDialog = dialog }, ansi: true);
        var plainRows = Render(State() with { CreationDialog = dialog });

        Assert.Contains(ansiRows, row => row.Contains("\e[7m"));
        Assert.Contains(plainRows, row => row.Contains("▸ "));
        Assert.Contains(plainRows, row => row.Contains("Right enter"));
    }

    [Fact]
    public void DirectoryPickerReservesRowsForInlineErrorsAndFillsRemainingListSpace()
    {
        var dialog = DirectoryDialog(30, notesMode: true, occupyCurrent: true);
        dialog.Confirm();

        var rows = Render(State() with { CreationDialog = dialog });
        var frame = string.Join('\n', rows);

        Assert.Equal(Height, rows.Count);
        Assert.Contains("already assigned", frame);
        Assert.Contains("▸ Use this directory", frame);
        Assert.Contains("folder-12", frame);
        Assert.Contains("Left back", frame);
    }

    private static AgentCreationDialog DirectoryDialog(
        int childCount, string? firstLabel = null, bool notesMode = false, bool occupyCurrent = false)
    {
        var directory = Directory.GetCurrentDirectory();
        var paths = Enumerable.Range(0, childCount)
            .Select(index => Path.Combine(directory, firstLabel is not null && index == 0
                ? firstLabel
                : $"folder-{index:D2}"))
            .ToArray();
        var dialog = new AgentCreationDialog(
            ["codex"], "codex", directory, occupyCurrent ? [directory] : [],
            getDirectories: _ => paths, notesMode: notesMode);
        dialog.Confirm();
        return dialog;
    }

    private static Style Style(string sgr)
        => StyledText.Parse($"\e[{sgr}mX")[0].Style;

    private static bool IsTopLeft(char c) => c is '┌' or '╭';
    private static bool IsBottomLeft(char c) => c is '└' or '╰';
    private static bool IsVertical(char c) => c is '│' or '|';

    private static StyledLine[] Chat(int count)
        => Enumerable.Range(0, count).Select(i => new StyledLine($"chat-{i}")).ToArray();

    /// <summary>Counts the chat panel's interior rows by scanning its left border column.</summary>
    private static int ChatInteriorRows(IReadOnlyList<string> rows)
    {
        var column = Width / 4;
        var bottom = rows.Count;
        for (var i = 1; i < rows.Count; i++)
        {
            if (IsBottomLeft(rows[i][column]))
            {
                bottom = i;
                break;
            }
        }

        return bottom - 1;
    }

    [Fact]
    public void MinimumSupportedSizeShowsSidebarChatStatusAndQueue()
    {
        var rows = Render(State(
            chat: [new StyledLine("hello chat")],
            queue: [new StyledLine("queued line")],
            status: "transcription: connected",
            help: WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true)));

        Assert.Equal(Height, rows.Count);
        Assert.Contains(rows, row => row.Contains("Sancho"));
        Assert.Contains(rows, row => row.Contains("hello chat"));
        Assert.Contains(rows, row => row.Contains("transcription: connected"));
        Assert.Contains(rows, row => row.Contains("queued line"));
    }

    [Fact]
    public void SidebarIsOneQuarterOfTheWidth()
    {
        var rows = Render(State(chat: [new StyledLine("chat")], status: "status"));

        var sidebarWidth = Width / 4;
        Assert.True(IsTopLeft(rows[0][0]));
        Assert.True(IsTopLeft(rows[0][sidebarWidth]), rows[0]);
    }

    [Fact]
    public void RosterSplitsAgents16Help8WithEightSingleLineAgents()
    {
        var roster = Enumerable.Range(1, 8)
            .Select(i => new StyledLine($"▸agent-{i} 🎤 🔊"))
            .ToArray();
        var state = State(roster: roster, help: Enumerable.Range(1, 10).Select(i => $"help-{i}").ToArray());

        var rows = Render(state);

        Assert.Equal(Height, rows.Count);
        Assert.Contains(rows.Take(16), row => row.Contains("Agents"));
        Assert.Contains(rows.Skip(16), row => row.Contains("Help"));
        Assert.Contains(rows.Take(16), row => row.Contains("agent-1"));
        Assert.Contains(rows.Skip(16), row => row.Contains("help-1"));
        Assert.Contains(rows.Take(16), row => row.Contains("agent-8"));
        Assert.DoesNotContain(rows.Skip(16), row => row.Contains("help-1 "));
        Assert.Contains(rows.Skip(16), row => row.Contains("help-10"));
    }

    [Fact]
    public void NoRosterKeepsFullHeightHelpAt80x24()
    {
        var rows = Render(State(help: ["Sancho", "line-2", "line-3"]));

        Assert.Equal(Height, rows.Count);
        Assert.Contains(rows, row => row.Contains("Sancho"));
        Assert.DoesNotContain(rows, row => row.Contains("Agents"));
    }

    [Fact]
    public void RosterKeepsSelectedAgentMarkerVisible()
    {
        var rows = Render(State(
            roster: [new StyledLine("▸api 🎤")]));

        Assert.Contains(rows.Take(16), row => row.Contains("▸api"));
        Assert.Contains(rows.Take(16), row => row.Contains("🎤"));
    }

    [Fact]
    public void LongSelectedRosterRowFoldsWithoutLosingItsMarkerOrAudioState()
    {
        var longName = "▸" + new string('x', 55) + " 🎤 🔊";

        var rows = Render(State(roster: [new StyledLine(longName)]));

        Assert.Equal(Height, rows.Count);
        Assert.DoesNotContain(rows, row => row.Contains("Terminal too small"));
        Assert.Contains(rows.Take(16), row => row.Contains("▸"));
        Assert.Contains(rows.Take(16), row => row.Contains("🔊"));
    }

    [Fact]
    public void RosterAt80x23ShowsResizeNotice()
    {
        var rows = Render(State(roster: [new StyledLine("▸api 🎤")]), height: 23);

        Assert.Contains(rows, row => row.Contains("Terminal too small"));
    }

    [Fact]
    public void BothRosterPanelsScrollIndependently()
    {
        var agents = Enumerable.Range(1, 16)
            .Select(i => new StyledLine($"agent-{i} 🎤"))
            .ToArray();
        var help = Enumerable.Range(1, 30).Select(i => $"help-{i}").ToArray();
        var agentsViewport = new ScrollViewport();
        var helpViewport = new ScrollViewport();
        var state = State(
            roster: agents,
            help: help,
            agentsViewport: agentsViewport,
            helpViewport: helpViewport);
        var before = Render(state);
        helpViewport.ScrollPage(ScrollDirection.Older);
        var after = Render(state);

        Assert.Equal(before.Take(16), after.Take(16));
        Assert.NotEqual(before.Skip(16), after.Skip(16));
    }

    [Fact]
    public void StatusAndQueueArePinnedWhileChatScrolls()
    {
        var chat = Enumerable.Range(0, 100)
            .Select(i => new StyledLine($"chat-{i}"))
            .ToArray();
        var viewport = new ScrollViewport();
        var state = State(
            chat: chat,
            queue: [new StyledLine("queued-one")],
            status: "transcription: connected",
            chatViewport: viewport);

        var atBottom = Render(state);
        viewport.ScrollPage(ScrollDirection.Older);
        var scrolledUp = Render(state);

        var statusIndex = atBottom.ToList().FindIndex(row => row.Contains("transcription: connected"));
        var scrolledIndex = scrolledUp.ToList().FindIndex(row => row.Contains("transcription: connected"));
        Assert.Equal(statusIndex, scrolledIndex);
        Assert.Contains("transcription: connected", atBottom[statusIndex]);
        Assert.Contains("▲ more above", atBottom[statusIndex]);
        Assert.DoesNotContain("▼ more below", atBottom[statusIndex]);
        Assert.Contains("▲ more above  ▼ more below", scrolledUp[scrolledIndex]);
        Assert.Contains(scrolledUp, row => row.Contains("queued-one"));
        Assert.NotEqual(atBottom, scrolledUp);
    }

    [Fact]
    public void StatusTextAlignsWithPanelContent()
    {
        var rows = Render(State(status: "transcription: connected"));

        var status = rows.Single(row => row.Contains("transcription: connected"));
        Assert.Equal(Width / 4 + 1, status.IndexOf("transcription", StringComparison.Ordinal));
    }

    [Fact]
    public void ChatRendersGlyphsAndSpeakerColours()
    {
        var me = Display.HistoryColor.Me.Ansi;
        var others = Display.HistoryColor.Others.Ansi;
        var claude = Display.HistoryColor.Claude.Ansi;

        var rows = Render(State(chat:
        [
            new StyledLine("Me: hi", me),
            new StyledLine("Others: yo", others),
            new StyledLine("assistant reply", claude),
        ]));

        Assert.Contains(rows, row => row.Contains("Me: hi"));
        Assert.Contains(rows, row => row.Contains("Others: yo"));
        Assert.Contains(rows, row => row.Contains("assistant reply"));

        var meStyle = Style("36");
        var othersStyle = Style("35");
        var claudeStyle = Style("38;5;214");
        Assert.NotEqual(meStyle.Foreground, othersStyle.Foreground);
        Assert.Equal(Color.FromInt32(214), claudeStyle.Foreground);
    }

    [Fact]
    public void DynamicBracketedTextRendersLiterally()
    {
        var rows = Render(State(
            chat: [new StyledLine("[bold] not markup")],
            status: "status [x]"));

        Assert.Contains(rows, row => row.Contains("[bold] not markup"));
        Assert.Contains(rows, row => row.Contains("status [x]"));
    }

    [Fact]
    public void ChatWrapsToThePaneWithoutOverflow()
    {
        var text = string.Join(' ', Enumerable.Repeat("word", 30)) + " 😀 end";
        var rows = Render(State(chat: [new StyledLine(text)]));

        Assert.All(rows, row => Assert.True(row.GetCellWidth() <= Width));
        var chatArea = string.Join('\n', rows);
        Assert.Contains("😀", chatArea);
        Assert.Contains("word", chatArea);
    }

    [Fact]
    public void HelpFitsTheSidebarAtMinimumSize()
    {
        var args = new CliArgs(
            Agent: "claude", Model: "small", Command: null, CommandArgs: [],
            ShowHelp: false, ShowVersion: false, Notes: true, Meeting: true)
        {
            DirectoryPath = "./project",
            AgentArguments = ["--dangerously-skip-permissions"],
        };
        var help = WorkspaceHelp.Compose(args, keyboardAvailable: true);

        var rows = Render(State(help: help));

        Assert.Equal(Height, rows.Count);
        Assert.DoesNotContain(rows, row => row.Contains("Terminal too small"));
        Assert.Contains(rows, row => row.Contains("Sancho"));
        Assert.Contains(rows, row => row.Contains("--meeting"));
        Assert.True(WorkspaceView.FoldLines(help, Width / 4 - 2).Count + 2 <= Height);
    }

    [Fact]
    public void RosterRendersOneLinePerAgentInAgentsPanelAndHelpBelow()
    {
        var rows = Render(State(
            help: ["Sancho", "Ctrl+C: interrupt/quit"],
            roster:
            [
                new StyledLine("▸api 🎤"),
                new StyledLine("web 🔇 🔊"),
            ]));

        Assert.Equal(Height, rows.Count);
        Assert.DoesNotContain(rows, row => row.Contains("Terminal too small"));
        Assert.Contains(rows.Take(16), row => row.Contains("▸api 🎤"));
        Assert.Contains(rows.Take(16), row => row.Contains("web 🔇 🔊"));
        Assert.Contains(rows.Take(16), row => row.Contains("🎤"));
        Assert.Contains(rows.Skip(16), row => row.Contains("Help"));
        Assert.Contains(rows.Skip(16), row => row.Contains("Ctrl+C"));
    }

    [Fact]
    public void RosterOverflowAt80x24CapsInsteadOfShowingTooSmall()
    {
        var roster = Enumerable.Range(1, 40)
            .Select(index => new StyledLine($"agent-{index} 🎤"))
            .ToArray();

        var rows = Render(State(roster: roster));

        Assert.Equal(Height, rows.Count);
        Assert.DoesNotContain(rows, row => row.Contains("Terminal too small"));
        Assert.Contains(rows.Take(16), row => row.Contains("agent-40"));
        Assert.Contains(rows.Take(16), row => row.Contains("🎤"));
    }

    [Fact]
    public void RosterLayoutShowsAgentsAndHelpPanels()
    {
        var rows = Render(State(
            help: ["Sancho", "Ctrl+C: interrupt/quit"],
            roster: [new StyledLine("▸api 🎤"), new StyledLine("web 🎤")]));

        Assert.Contains(rows.Take(16), row => row.Contains("▸api 🎤"));
        Assert.Contains(rows.Skip(16), row => row.Contains("Help"));
        Assert.Contains(rows.Skip(16), row => row.Contains("Ctrl+C"));
    }

    [Fact]
    public void NoRosterKeepsTheFullHeightHelpWithNoRosterLines()
    {
        var rows = Render(State(
            help: ["Sancho", "Ctrl+C: interrupt/quit"]));

        Assert.DoesNotContain(rows, row => row.Contains("▸"));
        Assert.Contains(rows, row => row.Contains("Ctrl+C"));
        Assert.True(IsBottomLeft(rows[^1][0]));
    }

    [Fact]
    public void HelpReflowsWhenTheSidebarNarrows()
    {
        var help = WorkspaceHelp.Compose(
            CliArgs.Parse([]) with { Agent = "claude", Model = "small" },
            keyboardAvailable: true);

        var narrow = WorkspaceView.FoldLines(help, 80 / 4 - 2);
        var wide = WorkspaceView.FoldLines(help, 120 / 4 - 2);

        Assert.True(narrow.Count >= wide.Count);
        Assert.Equal(Height, Render(State(help: help)).Count);
        Assert.Equal(40, Render(State(help: help), 120, 40).Count);
    }

    [Fact]
    public void QueueGrowsFromThreeToEightRowsAndShrinksWhenDrained()
    {
        Assert.Equal(3, WorkspaceView.QueueContentRows(Height, 0));
        Assert.Equal(5, WorkspaceView.QueueContentRows(Height, 5));
        Assert.Equal(8, WorkspaceView.QueueContentRows(Height, 20));

        var rows = Render(State(
            queue: Enumerable.Range(0, 5).Select(i => new StyledLine($"q{i}")).ToArray(),
            status: "status"));

        // Five content rows plus two borders sit above the input panel.
        Assert.True(rows[Height - 4].Contains('╰') || rows[Height - 4].Contains('└'));
        Assert.Contains(rows, row => row.Contains("q0"));
    }

    [Fact]
    public void QueueKeepsAChatMinimum()
    {
        Assert.Equal(8, WorkspaceView.QueueMaxContentRows(Height));
        var chatContent = Height - 4 - (WorkspaceView.QueueContentRows(Height, 20) + 2) - 2;
        Assert.True(chatContent >= 4);
    }

    [Fact]
    public void QueuePanelScrollsToReachEveryQueuedRow()
    {
        var queue = Enumerable.Range(0, 20).Select(i => new StyledLine($"q{i}")).ToArray();
        var viewport = new ScrollViewport();
        var state = State(queue: queue, queueViewport: viewport);

        var reachedOldest = false;
        for (var page = 0; page < 6; page++)
        {
            var rows = Render(state);
            if (rows.Any(row => row.Contains("q0")))
                reachedOldest = true;
            viewport.ScrollPage(ScrollDirection.Older);
        }

        Assert.True(reachedOldest);
    }

    [Fact]
    public void LiveDeltaAndIdleHintOccupyTheQueuePanel()
    {
        var live = Render(State(liveDelta: "live words"));
        Assert.Contains(live, row => row.Contains("▶ live words"));

        var idle = Render(State(hint: "🎤 Start talking…"));
        Assert.Contains(idle, row => row.Contains("🎤 Start talking…"));
    }

    [Fact]
    public void QueueOverflowKeepsAllRowsReachable()
    {
        var queue = Enumerable.Range(0, 20).Select(i => new StyledLine($"q{i}")).ToArray();
        var composed = WorkspaceView.ComposeQueueRows(queue, null, null, null, 58);

        Assert.Equal(20, composed.Count);
        Assert.DoesNotContain(composed, row => row.Text.Contains("+"));
    }

    [Theory]
    [InlineData(80, 24)]
    [InlineData(120, 40)]
    public void RenderedRowsFillTheTerminal(int width, int height)
    {
        var rows = WorkspaceView.Render(
            State(chat: [new StyledLine("chat")], status: "status"), width, height, ansi: false);

        Assert.Equal(height, rows.Count);
        Assert.All(rows, row => Assert.Equal(width, row.GetCellWidth()));
        // The input panel's bottom-right corner is the last row; its content
        // sits between the top and bottom borders.
        Assert.True(rows[^1][^1] is '╯' or '┘');
        Assert.Contains("❯", rows[^2]);
    }

    [Fact]
    public void InputPanelSitsBelowTheQueueAndChatHasThirteenRowsAtMinimum()
    {
        var rows = Render(State(chat: Chat(100), status: "status"));

        // Three rows: top border, one content row, bottom border.
        Assert.True(IsTopLeft(rows[^3][Width / 4]));
        Assert.True(IsVertical(rows[^2][Width / 4]));
        Assert.True(IsBottomLeft(rows[^1][Width / 4]));
        Assert.Contains("❯ Type a message…", rows[^2]);
        Assert.Equal(13, ChatInteriorRows(rows));
        Assert.DoesNotContain(
            rows.Take(rows.Count - 2), row => row.Contains("❯ Type a message…"));
    }

    [Fact]
    public void EmptyAvailableInputRowShowsThePlaceholder()
    {
        var rows = Render(State());

        Assert.Contains("❯ Type a message…", rows[^2]);
        Assert.DoesNotContain("▌", rows[^2]);
    }

    [Fact]
    public void DraftIsDrawnWithATrailingMarker()
    {
        var rows = Render(State(draft: "hello"));

        Assert.Contains("❯ hello▌", rows[^2]);
    }

    [Fact]
    public void LongDraftShowsItsTailAndKeepsTheMarkerVisible()
    {
        var draft = string.Concat(Enumerable.Repeat("abcdefghij", 30));
        var rows = Render(State(draft: draft));

        // The content never spills past the interior: the right border and the
        // marker both survive the trim.
        var interior = rows[^2][(Width / 4 + 1)..^1];
        Assert.True(
            interior.GetCellWidth() <= Width - Width / 4 - 2,
            $"input content must fit the panel interior ({interior.GetCellWidth()} cells)");
        Assert.Contains("❯ ", rows[^2]);
        Assert.EndsWith("▌", interior.TrimEnd());
        Assert.False(rows[^2].Contains(draft), "the whole draft cannot fit on one row");
    }

    [Fact]
    public void UnavailableInputRowShowsTheNoticeWithoutAMarker()
    {
        var rows = Render(State(inputAvailable: false));

        Assert.Contains("⏸ input unavailable", rows[^2]);
        Assert.DoesNotContain("❯", rows[^2]);
        Assert.DoesNotContain("▌", rows[^2]);
    }

    [Fact]
    public void DraftDoesNotChangeTheLayout()
    {
        var without = Render(State(chat: Chat(20), status: "status"));
        var with = Render(State(chat: Chat(20), status: "status", draft: "hello"));

        Assert.Equal(without.Count, with.Count);
        // Only the input content row differs; both borders are unchanged.
        Assert.Equal(without.SkipLast(2), with.SkipLast(2));
        Assert.Equal(without[^1], with[^1]);
        Assert.NotEqual(without[^2], with[^2]);
    }

    [Theory]
    [InlineData(79, 24)]
    [InlineData(80, 23)]
    public void TooSmallRendersOnlyTheCentredNotice(int width, int height)
    {
        var rows = WorkspaceView.Render(State(chat: Chat(100)), width, height);

        Assert.Equal(height, rows.Count);
        Assert.Single(rows, row => row.Contains("Terminal too small"));
        Assert.DoesNotContain(rows, row => row.Contains("chat"));
        Assert.DoesNotContain(rows, row => row.Contains("▲"));
        Assert.DoesNotContain(rows, row => row.Contains("▼"));
        Assert.DoesNotContain(rows, row => row.Contains("more above"));
        Assert.DoesNotContain(rows, row => row.Contains("more below"));
    }

    [Fact]
    public void ResizePreservesChatQueueAndScroll()
    {
        var chat = Enumerable.Range(0, 100).Select(i => new StyledLine($"chat-{i}")).ToArray();
        var viewport = new ScrollViewport();
        var state = State(
            chat: chat,
            queue: [new StyledLine("queued")],
            status: "status",
            chatViewport: viewport);

        var wide = Render(state, 120, 40);
        viewport.ScrollPage(ScrollDirection.Older);
        var narrow = Render(state, 70, 30);
        var wideAgain = Render(state, 120, 40);

        Assert.Contains(narrow, row => row.Contains("Terminal too small"));
        Assert.Contains(wide, row => row.Contains("chat-99"));
        Assert.Contains(wideAgain, row => row.Contains("queued"));
        Assert.False(viewport.Following);
    }

    [Fact]
    public void MeterOnlyUpdateChangesOnlyTheStatusRow()
    {
        var first = Render(State(
            chat: [new StyledLine("chat-0"), new StyledLine("chat-1")],
            queue: [new StyledLine("queued")],
            status: "transcription: connected   mic: [▁▂]"));
        var second = Render(State(
            chat: [new StyledLine("chat-0"), new StyledLine("chat-1")],
            queue: [new StyledLine("queued")],
            status: "transcription: connected   mic: [▃▄]"));

        var changed = first
            .Select((row, index) => (row, index))
            .Where(pair => pair.row != second[pair.index])
            .ToList();

        Assert.Single(changed);
        Assert.Contains("transcription", changed[0].row);
    }

    [Fact]
    public void SidebarFillsFullHeightWithNoInteractiveControlsOrFlags()
    {
        var help = WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: false);
        Assert.NotEmpty(help);

        var rows = Render(State(help: help));

        Assert.True(IsTopLeft(rows[0][0]));
        Assert.True(IsBottomLeft(rows[^1][0]));
        for (var row = 1; row < rows.Count - 1; row++)
            Assert.True(IsVertical(rows[row][0]), $"sidebar gap on row {row}");
    }

    [Fact]
    public void FollowingChatShowsTheOlderCueOnly()
    {
        var rows = Render(State(chat: Chat(100), status: "transcription: connected"));

        var status = rows.Single(row => row.Contains("transcription: connected"));
        Assert.Contains("▲ more above", status);
        Assert.DoesNotContain("▼ more below", status);
    }

    [Fact]
    public void EmptyChatShowsNoCue()
    {
        var rows = Render(State(status: "transcription: connected"));

        Assert.DoesNotContain(rows, row => row.Contains("▲"));
        Assert.DoesNotContain(rows, row => row.Contains("▼"));
        Assert.Contains(rows, row => row.Contains("transcription: connected"));
    }

    [Fact]
    public void ChatShorterThanTheViewportShowsNoCue()
    {
        var rows = Render(State(chat: Chat(5), status: "transcription: connected"));

        Assert.DoesNotContain(rows, row => row.Contains("more above") || row.Contains("more below"));
    }

    [Fact]
    public void ExactFitChatShowsNoCue()
    {
        var rows = Render(State(chat: Chat(13), status: "transcription: connected"));

        Assert.DoesNotContain(rows, row => row.Contains("▲") || row.Contains("▼"));
    }

    [Fact]
    public void OneLineUpShowsBothCues()
    {
        var viewport = new ScrollViewport();
        var state = State(chat: Chat(100), status: "transcription: connected", chatViewport: viewport);
        Render(state);
        viewport.ScrollLine(ScrollDirection.Older);

        var rows = Render(state);
        var status = rows.Single(row => row.Contains("transcription: connected"));
        Assert.Contains("▲ more above", status);
        Assert.Contains("▼ more below", status);
        Assert.True(
            status.IndexOf("▲ more above", StringComparison.Ordinal)
                < status.IndexOf("▼ more below", StringComparison.Ordinal));
    }

    [Fact]
    public void OldestRowShowsTheNewerCueOnly()
    {
        var viewport = new ScrollViewport();
        var state = State(chat: Chat(100), status: "transcription: connected", chatViewport: viewport);
        Render(state);
        while (viewport.HasOlderHidden)
            viewport.ScrollPage(ScrollDirection.Older);

        var rows = Render(state);
        var status = rows.Single(row => row.Contains("transcription: connected"));
        Assert.Contains("▼ more below", status);
        Assert.DoesNotContain("▲ more above", status);
    }

    [Fact]
    public void BackAtTheBottomRestoresTheOlderCueOnly()
    {
        var viewport = new ScrollViewport();
        var state = State(chat: Chat(100), status: "transcription: connected", chatViewport: viewport);
        Render(state);
        viewport.ScrollPage(ScrollDirection.Older);
        viewport.ScrollPage(ScrollDirection.Newer);

        var rows = Render(state);
        var status = rows.Single(row => row.Contains("transcription: connected"));
        Assert.Contains("▲ more above", status);
        Assert.DoesNotContain("▼ more below", status);
    }

    [Fact]
    public void NewChatRowsWhileScrolledUpLeaveTheWindowAndTouchAtMostTheFooter()
    {
        var viewport = new ScrollViewport();
        var before = State(chat: Chat(100), status: "transcription: connected", chatViewport: viewport);
        Render(before);
        while (viewport.HasOlderHidden)
            viewport.ScrollPage(ScrollDirection.Older);
        var beforeFrame = Render(before);

        var grown = State(
            chat: Chat(103), status: "transcription: connected", chatViewport: viewport, chatAppended: 3);
        var afterFrame = Render(grown);

        var statusIndex = beforeFrame.ToList().FindIndex(row => row.Contains("transcription: connected"));
        Assert.True(statusIndex >= 0, "the status row must be present in the frame");
        Assert.Equal(beforeFrame.Count, afterFrame.Count);
        // New rows arrive off-screen while anchored at the oldest row: every
        // non-status row must be byte-identical, so the visible window did not move.
        for (var i = 0; i < beforeFrame.Count; i++)
        {
            if (i == statusIndex)
                continue;
            Assert.True(
                beforeFrame[i] == afterFrame[i],
                $"Chat rows arriving while scrolled up must not move the window; row {i} changed.");
        }
        Assert.Contains(afterFrame, row => row.Contains("▼ more below"));
        Assert.DoesNotContain(afterFrame, row => row.Contains("▲ more above"));
    }

    [Fact]
    public void CueSitsFlushRightIsDimAndAddsNoRows()
    {
        var withCue = Render(State(chat: Chat(100), status: "transcription: connected"));
        var withoutCue = Render(State(chat: Chat(1), status: "transcription: connected"));

        Assert.Equal(Height, withCue.Count);
        Assert.Equal(Height, withoutCue.Count);

        var status = withCue.Single(row => row.Contains("transcription: connected"));
        Assert.EndsWith("▲ more above", status);
        var cue = "▲ more above";
        var cueIndex = status.IndexOf(cue, StringComparison.Ordinal);
        Assert.Equal(Width, status.GetCellWidth());
        Assert.Equal(Width - cue.GetCellWidth(), status[..cueIndex].GetCellWidth());
        Assert.Single(withCue, row => row.Contains("▲ more above"));
        Assert.Single(withoutCue, row => row.Contains("transcription: connected"));

        var cueRun = WorkspaceView.ComposeStatusRow(
            new StyledLine(" transcription: connected"),
            olderHidden: true,
            newerHidden: false,
            Width - Width / 4).Last();
        Assert.True(cueRun.Style.Decoration.HasFlag(Decoration.Dim));

        Assert.Equal(13, ChatInteriorRows(withCue));
        Assert.Equal(13, ChatInteriorRows(withoutCue));
    }

    [Fact]
    public void LongStatusTruncatesWhileTheCueStaysWhole()
    {
        var viewport = new ScrollViewport();
        var status = "transcription: connected " + new string('z', 36) + "TAIL";
        var state = State(chat: Chat(100), status: status, chatViewport: viewport);
        Render(state);
        viewport.ScrollLine(ScrollDirection.Older);

        var rows = Render(state);
        var statusRow = rows.Single(row => row.Contains("transcription"));
        Assert.EndsWith("▼ more below", statusRow);
        Assert.Contains("▲ more above", statusRow);
        Assert.DoesNotContain("TAIL", statusRow);
        Assert.Equal(Width, statusRow.GetCellWidth());
    }

    [Fact]
    public void TruncatedStyledStatusKeepsThePartialRunStyleAndTheCueWhole()
    {
        // Green status text longer than the 46-cell budget, so the cut lands
        // inside the green run; the surviving partial run must keep its style
        // and the dim cue must not inherit it.
        var status = new StyledLine(
            " transcription: connected " + new string('z', 60)
                + Display.HistoryColor.Default.Ansi + "   mic: [▁▂▃▄▅▆▇█]",
            Display.HistoryColor.Ok.Ansi);

        var runs = WorkspaceView.ComposeStatusRow(
            status, olderHidden: true, newerHidden: false, width: 60);

        var cue = runs[^1];
        Assert.Equal("▲ more above", cue.Text);
        Assert.True(cue.Style.Decoration.HasFlag(Decoration.Dim));
        Assert.Equal(Color.Default, cue.Style.Foreground);

        var connection = runs.Single(run => run.Text.Contains("transcription"));
        Assert.Equal(Color.FromInt32(2), connection.Style.Foreground);
        Assert.Equal(46, connection.Text.GetCellWidth());
        Assert.DoesNotContain(runs, run => run.Text.Contains("mic:"));
        Assert.Equal(60, runs.Sum(run => run.Text.GetCellWidth()));
    }

    [Fact]
    public void CueAppearsEvenWithNoStatusText()
    {
        var rows = Render(State(chat: Chat(100)));

        Assert.Contains(rows, row => row.Contains("▲ more above"));
    }
}
