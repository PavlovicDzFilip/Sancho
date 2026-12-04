using Sancho.Console;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Spectre.Console;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Pre-folded workspace rows: scrolling, mute and status repaints reuse the
/// cached display rows, a width change re-folds, an append folds only the new
/// line, and a wrapped append anchors by folded rows on every cache path.
/// </summary>
public class WorkspaceFoldCacheTests
{
    private const int Width = 80;
    private const int Height = 24;

    private static WorkspaceState State(
        IReadOnlyList<StyledLine>? chat = null,
        IReadOnlyList<StyledLine>? queue = null,
        string? liveDelta = null,
        string? hint = null,
        string? hintAnsi = null,
        string? status = null,
        IReadOnlyList<string>? help = null,
        ScrollViewport? chatViewport = null,
        ScrollViewport? queueViewport = null,
        int chatAppended = 0,
        int chatTrimmed = 0,
        int queueAppended = 0,
        int queueTrimmed = 0,
        ChatFoldCache? chatFold = null,
        QueueFoldCache? queueFold = null)
        => new(
            chat ?? [],
            queue ?? [],
            liveDelta,
            hint,
            hintAnsi,
            status,
            null,
            help ?? ["Sancho"],
            chatViewport ?? new ScrollViewport(),
            queueViewport ?? new ScrollViewport(),
            chatAppended,
            chatTrimmed,
            queueAppended,
            queueTrimmed,
            chatFold,
            queueFold);

    private static StyledLine[] Chat(int count)
        => Enumerable.Range(0, count).Select(i => new StyledLine($"chat-{i}")).ToArray();

    private static IReadOnlyList<string> Render(
        WorkspaceState state, int width = Width, int height = Height, bool ansi = false)
        => WorkspaceView.Render(state, width, height, ansi);

    /// <summary>The chat panel's interior, right of the sidebar, found by its bottom-left corner.</summary>
    private static IReadOnlyList<string> ChatContentRows(IReadOnlyList<string> frame)
    {
        var column = Width / 4;
        var bottom = frame.Count;
        for (var i = 1; i < frame.Count; i++)
        {
            if (frame[i][column] is '└' or '╰')
            {
                bottom = i;
                break;
            }
        }

        return frame.Skip(1).Take(bottom - 1).Select(RightRegion).ToArray();
    }

    /// <summary>The queue panel's rows, which sit above the three-row input panel.</summary>
    private static IReadOnlyList<string> QueueRegionRows(
        IReadOnlyList<string> frame, int queueContentRows)
        => frame
            .Skip(frame.Count - WorkspaceView.InputPanelRows - (queueContentRows + 2))
            .Take(queueContentRows + 2)
            .Select(RightRegion)
            .ToArray();

    private static string RightRegion(string row) => row[(Width / 4)..];

    [Fact]
    public void ScrollRepaintReusesFoldedRows()
    {
        var cache = new ChatFoldCache();
        var viewport = new ScrollViewport();
        var chat = Chat(100);
        var state = State(
            chat: chat,
            status: "transcription: connected",
            chatViewport: viewport,
            chatFold: cache);

        var atBottom = Render(state);
        Assert.Equal(100, cache.LinesFolded);
        Assert.Contains(atBottom, row => row.Contains("chat-99"));

        viewport.ScrollPage(ScrollDirection.Older);
        var scrolled = Render(state);

        Assert.Equal(100, cache.LinesFolded);
        Assert.Contains(scrolled, row => row.Contains("chat-75"));
        Assert.DoesNotContain(scrolled, row => row.Contains("chat-99"));
    }

    [Fact]
    public void StatusOnlyRepaintReusesFoldedRows()
    {
        var cache = new ChatFoldCache();
        var viewport = new ScrollViewport();
        var chat = Chat(20);

        var first = Render(State(chat: chat, status: "alpha", chatViewport: viewport, chatFold: cache));
        var folded = cache.LinesFolded;
        var second = Render(State(chat: chat, status: "beta", chatViewport: viewport, chatFold: cache));

        Assert.Equal(folded, cache.LinesFolded);
        var changed = first
            .Select((row, index) => (row, index))
            .Where(pair => pair.row != second[pair.index])
            .ToList();
        Assert.Single(changed);
        Assert.Contains("alpha", changed[0].row);
        Assert.Contains("beta", second[changed[0].index]);
    }

    [Fact]
    public void MuteRepaintReusesFoldedRows()
    {
        var cache = new ChatFoldCache();
        var viewport = new ScrollViewport();
        var chat = Chat(20);

        Render(State(
            chat: chat,
            status: "transcription: connected   mic: [▁]",
            chatViewport: viewport,
            chatFold: cache));
        var folded = cache.LinesFolded;

        var muted = Render(State(
            chat: chat,
            status: "🔇 muted",
            chatViewport: viewport,
            chatFold: cache));

        Assert.Equal(folded, cache.LinesFolded);
        Assert.Contains(muted, row => row.Contains("muted"));
    }

    [Fact]
    public void HeightOnlyResizeReusesFoldedRows()
    {
        var cache = new ChatFoldCache();
        var viewport = new ScrollViewport();
        var chat = Chat(100);
        var queue = new[] { new StyledLine("q0"), new StyledLine("q1") };

        var shorter = Render(
            State(chat: chat, queue: queue, status: "status", chatViewport: viewport, chatFold: cache),
            80, 24);
        var folded = cache.LinesFolded;

        var taller = Render(
            State(chat: chat, queue: queue, status: "status", chatViewport: viewport, chatFold: cache),
            80, 25);

        Assert.Equal(folded, cache.LinesFolded);
        Assert.Equal(25, taller.Count);

        // Only the visible window height changes: rows shared with the shorter
        // frame are byte-identical, aligned at the newest (bottom) row.
        var shortChat = ChatContentRows(shorter);
        var tallChat = ChatContentRows(taller);
        var shared = Math.Min(shortChat.Count, tallChat.Count);
        Assert.Equal(
            shortChat.Skip(shortChat.Count - shared),
            tallChat.Skip(tallChat.Count - shared));

        var queueContent = WorkspaceView.QueueContentRows(24, queue.Length);
        Assert.Equal(
            QueueRegionRows(shorter, queueContent),
            QueueRegionRows(taller, queueContent));
    }

    [Fact]
    public void WidthChangeRefoldsTheRetainedChat()
    {
        var cache = new ChatFoldCache();
        var viewport = new ScrollViewport();
        var longLine = new StyledLine(string.Join(' ', Enumerable.Repeat("WXYZ", 60)));
        var chat = Chat(20).Append(longLine).ToArray();

        var wide = Render(
            State(chat: chat, status: "status", chatViewport: viewport, chatFold: cache), 120, 40);
        Assert.Equal(21, cache.LinesFolded);
        var wideRows = wide.Count(row => row.Contains("WXYZ"));
        Assert.True(wideRows > 0);

        var narrow = Render(
            State(chat: chat, status: "status", chatViewport: viewport, chatFold: cache), 80, 24);

        Assert.Equal(42, cache.LinesFolded);
        Assert.Equal(Height, narrow.Count);
        Assert.All(narrow, row => Assert.Equal(80, row.GetCellWidth()));

        // The same long line wraps into more display rows at the narrower width.
        var narrowRows = narrow.Count(row => row.Contains("WXYZ"));
        Assert.True(
            narrowRows > wideRows,
            $"the narrow width must wrap the long line into more rows ({narrowRows} vs {wideRows})");
    }

    [Fact]
    public void AppendFoldsOnlyTheNewLine()
    {
        var cache = new ChatFoldCache();
        var viewport = new ScrollViewport();
        var chat = Chat(10);
        Render(State(chat: chat, chatViewport: viewport, chatFold: cache));
        Assert.Equal(10, cache.LinesFolded);

        var grown = chat.Append(new StyledLine("chat-new")).ToArray();
        var frame = Render(
            State(chat: grown, chatAppended: 1, chatViewport: viewport, chatFold: cache));

        Assert.Equal(11, cache.LinesFolded);
        Assert.Contains(frame, row => row.Contains("chat-new"));
    }

    [Fact]
    public void FrontTrimAtCapacityDropsTheCorrespondingRows()
    {
        var cache = new ChatFoldCache();
        var viewport = new ScrollViewport();
        var chat = Chat(2000);

        Render(State(chat: chat, status: "status", chatViewport: viewport, chatFold: cache));
        for (var i = 0; i < 200; i++)
            viewport.ScrollPage(ScrollDirection.Older);
        Render(State(chat: chat, status: "status", chatViewport: viewport, chatFold: cache));

        cache.NoteTrimmed();
        var grown = chat[1..].Append(new StyledLine("chat-new")).ToArray();
        var frame = Render(
            State(chat: grown, chatAppended: 1, status: "status", chatViewport: viewport, chatFold: cache));

        // The guard matches the surviving front, so only the new line is folded.
        Assert.Equal(2001, cache.LinesFolded);
        Assert.Contains(frame, row => row.Contains("chat-1"));
        Assert.DoesNotContain(frame, row => row.Contains("chat-0"));
        Assert.Contains(frame, row => row.Contains("▼ more below"));
    }

    [Fact]
    public void RewrittenFrontWithoutRecordedTrimFullFolds()
    {
        var cache = new ChatFoldCache();
        var viewport = new ScrollViewport();
        var chat = Chat(10);
        Render(State(chat: chat, chatViewport: viewport, chatFold: cache));
        Assert.Equal(10, cache.LinesFolded);

        var rewritten = chat.ToArray();
        rewritten[0] = new StyledLine("rewritten-front");
        var frame = Render(State(chat: rewritten, chatViewport: viewport, chatFold: cache));

        Assert.Equal(20, cache.LinesFolded);
        Assert.Contains(frame, row => row.Contains("rewritten-front"));
    }

    [Fact]
    public void NoteTrimThenWidthChangeRebuildsSpansAndClearsPending()
    {
        var cache = new ChatFoldCache();
        var lines = Chat(10);
        cache.Refresh(lines, 40, 0);
        Assert.Equal(10, cache.LinesFolded);

        cache.NoteTrimmed();
        var trimmed = lines[1..];
        var afterWidth = cache.Refresh(trimmed, 30, 0);

        Assert.Equal(19, cache.LinesFolded);
        Assert.Equal(9, afterWidth.Rows.Count);
        Assert.Equal("chat-1", afterWidth.Rows[0].Text);

        var next = trimmed.Append(new StyledLine("chat-new")).ToArray();
        var appended = cache.Refresh(next, 30, 1);

        // The pending trim was cleared by the full fold, so only the new line folds.
        Assert.Equal(20, cache.LinesFolded);
        Assert.Equal(10, appended.Rows.Count);
        Assert.Equal(1, appended.AppendedRows);
        Assert.Equal("chat-new", appended.Rows[^1].Text);
    }

    [Fact]
    public void WarmColdAndNoCacheMatchForAWrappedAppendWhileScrolledUp()
    {
        var baseChat = Chat(100);
        var wrapped = new StyledLine(new string('w', 120));
        var grown = baseChat.Append(wrapped).ToArray();

        var warmCache = new ChatFoldCache();
        var warmViewport = new ScrollViewport();
        Render(State(chat: baseChat, status: "status", chatViewport: warmViewport, chatFold: warmCache));
        warmViewport.ScrollPage(ScrollDirection.Older);
        Render(State(chat: baseChat, status: "status", chatViewport: warmViewport, chatFold: warmCache));
        var warmFrame = Render(State(
            chat: grown, chatAppended: 1, status: "status", chatViewport: warmViewport, chatFold: warmCache));

        var freshCache = new ChatFoldCache();
        var freshViewport = new ScrollViewport();
        Render(State(chat: baseChat, status: "status", chatViewport: freshViewport));
        freshViewport.ScrollPage(ScrollDirection.Older);
        Render(State(chat: baseChat, status: "status", chatViewport: freshViewport));
        var freshFrame = Render(State(
            chat: grown, chatAppended: 1, status: "status", chatViewport: freshViewport, chatFold: freshCache));

        var noCacheViewport = new ScrollViewport();
        Render(State(chat: baseChat, status: "status", chatViewport: noCacheViewport));
        noCacheViewport.ScrollPage(ScrollDirection.Older);
        Render(State(chat: baseChat, status: "status", chatViewport: noCacheViewport));
        var noCacheFrame = Render(State(
            chat: grown, chatAppended: 1, status: "status", chatViewport: noCacheViewport));

        Assert.Equal(3, TextFold.FoldLine(wrapped, 58).Count);
        Assert.Equal(warmFrame, freshFrame);
        Assert.Equal(warmFrame, noCacheFrame);
        Assert.Equal(warmViewport.ScrollFromBottom, freshViewport.ScrollFromBottom);
        Assert.Equal(warmViewport.ScrollFromBottom, noCacheViewport.ScrollFromBottom);
        Assert.Equal(warmViewport.HasOlderHidden, freshViewport.HasOlderHidden);
        Assert.Equal(warmViewport.HasOlderHidden, noCacheViewport.HasOlderHidden);
        Assert.Equal(warmViewport.HasNewerHidden, freshViewport.HasNewerHidden);
        Assert.Equal(warmViewport.HasNewerHidden, noCacheViewport.HasNewerHidden);
    }

    [Fact]
    public void TooSmallRenderLeavesTheCacheWarm()
    {
        var cache = new ChatFoldCache();
        var viewport = new ScrollViewport();
        var chat = Chat(50);
        var first = Render(State(chat: chat, status: "status", chatViewport: viewport, chatFold: cache));
        var folded = cache.LinesFolded;

        var notice = Render(
            State(chat: chat, status: "status", chatViewport: viewport, chatFold: cache), 70, 30);
        Assert.Contains(notice, row => row.Contains("Terminal too small"));
        Assert.Equal(folded, cache.LinesFolded);

        var again = Render(State(chat: chat, status: "status", chatViewport: viewport, chatFold: cache));
        Assert.Equal(folded, cache.LinesFolded);
        Assert.Equal(first, again);
    }

    [Fact]
    public void QueueRepaintDoesNotRefoldOnScrollOrStatus()
    {
        var chatCache = new ChatFoldCache();
        var queueCache = new QueueFoldCache();
        var chatViewport = new ScrollViewport();
        var queue = Enumerable.Range(0, 5).Select(i => new StyledLine($"q{i}")).ToArray();
        var chat = Chat(50);

        Render(State(chat: chat, queue: queue, status: "alpha",
            chatViewport: chatViewport, chatFold: chatCache, queueFold: queueCache));
        var folded = queueCache.LinesFolded;

        chatViewport.ScrollPage(ScrollDirection.Older);
        Render(State(chat: chat, queue: queue, status: "alpha",
            chatViewport: chatViewport, chatFold: chatCache, queueFold: queueCache));
        Assert.Equal(folded, queueCache.LinesFolded);

        Render(State(chat: chat, queue: queue, status: "beta",
            chatViewport: chatViewport, chatFold: chatCache, queueFold: queueCache));
        Assert.Equal(folded, queueCache.LinesFolded);
    }

    [Fact]
    public void QueueEqualContentRepaintFoldsNothing()
    {
        var cache = new QueueFoldCache();
        var viewport = new ScrollViewport();
        var first = new[] { new StyledLine("q0"), new StyledLine("q1") };
        var second = new[] { new StyledLine("q0"), new StyledLine("q1") };

        Render(State(queue: first, queueViewport: viewport, queueFold: cache));
        var folded = cache.LinesFolded;
        Render(State(queue: second, queueViewport: viewport, queueFold: cache));

        Assert.Equal(folded, cache.LinesFolded);
    }

    [Fact]
    public void QueueHintAnsiChangeRefoldsQueue()
    {
        var chatCache = new ChatFoldCache();
        var queueCache = new QueueFoldCache();
        var viewport = new ScrollViewport();
        var chat = Chat(20);

        Render(State(chat: chat, hint: "hint", hintAnsi: "\e[2m", status: "status",
            chatViewport: viewport, chatFold: chatCache, queueFold: queueCache), ansi: true);
        var queueFolded = queueCache.LinesFolded;
        var chatFolded = chatCache.LinesFolded;

        Render(State(chat: chat, hint: "hint", hintAnsi: "\e[32m", status: "status",
            chatViewport: viewport, chatFold: chatCache, queueFold: queueCache), ansi: true);

        Assert.True(queueCache.LinesFolded > queueFolded);
        Assert.Equal(chatFolded, chatCache.LinesFolded);

        var direct = new QueueFoldCache().Refresh([], null, "hint", "\e[32m", 58, 0).Rows;
        Assert.Equal("  hint", direct[^1].Text);
        Assert.Equal("\e[32m", direct[^1].Ansi);
    }

    [Fact]
    public void QueueContentChangeFoldsOnlyTheQueue()
    {
        var chatCache = new ChatFoldCache();
        var queueCache = new QueueFoldCache();
        var viewport = new ScrollViewport();
        var chat = Chat(20);
        var one = new[] { new StyledLine("q0") };
        var two = new[] { new StyledLine("q0"), new StyledLine("q1") };

        Render(State(chat: chat, queue: one, status: "status",
            chatViewport: viewport, chatFold: chatCache, queueFold: queueCache));
        var chatFolded = chatCache.LinesFolded;
        var queueFolded = queueCache.LinesFolded;

        var grown = Render(State(chat: chat, queue: two, status: "status",
            chatViewport: viewport, chatFold: chatCache, queueFold: queueCache));
        Assert.True(queueCache.LinesFolded > queueFolded);
        Assert.Equal(chatFolded, chatCache.LinesFolded);
        Assert.Contains(grown, row => row.Contains("q1"));

        var live = Render(State(chat: chat, queue: two, liveDelta: "live words", status: "status",
            chatViewport: viewport, chatFold: chatCache, queueFold: queueCache));
        Assert.Contains(live, row => row.Contains("▶ live words"));

        var idle = Render(State(chat: chat, queue: [], hint: "start talking",
            hintAnsi: "\e[2m", status: "status",
            chatViewport: viewport, chatFold: chatCache, queueFold: queueCache));
        Assert.Contains(idle, row => row.Contains("start talking"));
        Assert.Equal(chatFolded, chatCache.LinesFolded);
    }

    [Fact]
    public void QueueWidthChangeRefoldsOnlyTheQueue()
    {
        var chatCache = new ChatFoldCache();
        var queueCache = new QueueFoldCache();
        var viewport = new ScrollViewport();
        var queue = new[] { new StyledLine("q0"), new StyledLine("q1") };

        Render(State(queue: queue, status: "status",
            chatViewport: viewport, chatFold: chatCache, queueFold: queueCache), 120, 40);
        var queueFolded = queueCache.LinesFolded;
        var chatFolded = chatCache.LinesFolded;

        Render(State(queue: queue, status: "status",
            chatViewport: viewport, chatFold: chatCache, queueFold: queueCache), 80, 24);

        Assert.True(queueCache.LinesFolded > queueFolded);
        Assert.Equal(chatFolded, chatCache.LinesFolded);
    }

    [Fact]
    public void QueueWarmColdAndNoCacheMatchForAWrappedAppendWhileScrolledUp()
    {
        var chat = Chat(10);
        var baseQueue = Enumerable.Range(0, 20).Select(i => new StyledLine($"q{i}")).ToArray();
        var wrapped = new StyledLine(new string('w', 120));
        var grown = baseQueue.Append(wrapped).ToArray();

        var warmCache = new QueueFoldCache();
        var warmViewport = new ScrollViewport();
        Render(State(chat: chat, queue: baseQueue, status: "status",
            queueViewport: warmViewport, queueFold: warmCache));
        warmViewport.ScrollPage(ScrollDirection.Older);
        Render(State(chat: chat, queue: baseQueue, status: "status",
            queueViewport: warmViewport, queueFold: warmCache));
        var warmFrame = Render(State(chat: chat, queue: grown, queueAppended: 1, status: "status",
            queueViewport: warmViewport, queueFold: warmCache));

        var freshCache = new QueueFoldCache();
        var freshViewport = new ScrollViewport();
        Render(State(chat: chat, queue: baseQueue, status: "status", queueViewport: freshViewport));
        freshViewport.ScrollPage(ScrollDirection.Older);
        Render(State(chat: chat, queue: baseQueue, status: "status", queueViewport: freshViewport));
        var freshFrame = Render(State(chat: chat, queue: grown, queueAppended: 1, status: "status",
            queueViewport: freshViewport, queueFold: freshCache));

        var noCacheViewport = new ScrollViewport();
        Render(State(chat: chat, queue: baseQueue, status: "status", queueViewport: noCacheViewport));
        noCacheViewport.ScrollPage(ScrollDirection.Older);
        Render(State(chat: chat, queue: baseQueue, status: "status", queueViewport: noCacheViewport));
        var noCacheFrame = Render(State(chat: chat, queue: grown, queueAppended: 1, status: "status",
            queueViewport: noCacheViewport));

        Assert.Equal(warmFrame, freshFrame);
        Assert.Equal(warmFrame, noCacheFrame);
        Assert.Equal(warmViewport.ScrollFromBottom, freshViewport.ScrollFromBottom);
        Assert.Equal(warmViewport.ScrollFromBottom, noCacheViewport.ScrollFromBottom);
        Assert.Equal(warmViewport.HasOlderHidden, freshViewport.HasOlderHidden);
        Assert.Equal(warmViewport.HasOlderHidden, noCacheViewport.HasOlderHidden);
        Assert.Equal(warmViewport.HasNewerHidden, freshViewport.HasNewerHidden);
        Assert.Equal(warmViewport.HasNewerHidden, noCacheViewport.HasNewerHidden);
    }

    [Fact]
    public void QueueArrivalSurvivesATooSmallFrame()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = new Display(writer, () => size, OutputMode.Interactive, () => true);
        display.Start(WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true));

        var baseQueue = Enumerable.Range(0, 20)
            .Select(i => new Display.TranscriptLine($"q{i}"))
            .ToArray();
        display.Transcript.Set(baseQueue, currentDelta: null);
        display.Transcript.SetStatus(
            "transcription: connected   mic: [▁]", "transcription: connected", Display.HistoryColor.Ok);

        display.Scroll(ScrollTarget.Queue, ScrollUnit.Page, ScrollDirection.Older);
        var before = display.LastFrame.ToArray();
        var beforeOffset = display.QueueViewport.ScrollFromBottom;
        Assert.True(beforeOffset > 0, "the queue must be scrolled up before the too-small frame");

        size = (70, 30);
        var wrapped = new string('w', 120);
        display.Transcript.Set(
            baseQueue.Append(new Display.TranscriptLine(wrapped)).ToArray(), currentDelta: null);
        Assert.Contains(display.LastFrame, row => row.Contains("Terminal too small"));

        size = (80, 24);
        display.Transcript.SetStatus(
            "transcription: connected   mic: [▁]", "transcription: connected", Display.HistoryColor.Ok);

        // The wrapped line folds to its composed-row span (the queued prefix
        // splits before the word, so the span is measured on the composed text);
        // the anchor moved by that span and the same queue window stayed on screen.
        var appendedSpan = TextFold.FoldLine(new StyledLine($"  ⏳ {wrapped}"), 58).Count;
        Assert.Equal(beforeOffset + appendedSpan, display.QueueViewport.ScrollFromBottom);
        Assert.Equal(before, display.LastFrame);
    }

    [Fact]
    public void DisplayAppendThroughTheRealPathFoldsOnlyTheNewLine()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = new Display(writer, () => size, OutputMode.Interactive, () => true);
        display.Start(WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true));

        for (var i = 0; i < 20; i++)
            display.History.AppendLine($"chat-{i}");
        var warm = display.ChatLinesFolded;
        Assert.Equal(20, warm);

        display.Scroll(ScrollTarget.Chat, ScrollUnit.Page, ScrollDirection.Older);
        Assert.Equal(warm, display.ChatLinesFolded);

        display.History.AppendLine("chat-new");
        Assert.Equal(warm + 1, display.ChatLinesFolded);
    }

    [Fact]
    public void WorkspaceStateChatIsTheRetainedHistoryList()
    {
        using var writer = new StringWriter();
        (int, int) size = (80, 24);
        using var display = new Display(writer, () => size, OutputMode.Interactive, () => true);
        display.Start(WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true));
        display.History.AppendLine("one");
        display.History.AppendLine("two");

        Assert.True(ReferenceEquals(display.History.Lines, display.LastRenderedChat));
    }

    [Fact]
    public void QueueColdComposeMatchesCachedCompose()
    {
        var queue = new[] { new StyledLine("q0"), new StyledLine("q1") };

        var expected = QueueFoldCache.Compose(queue, "live", "hint", "\e[2m", 40, 1);
        var actual = new QueueFoldCache().Refresh(queue, "live", "hint", "\e[2m", 40, 1);

        Assert.Equal(expected.Rows, actual.Rows);
        Assert.Equal(expected.AppendedRows, actual.AppendedRows);

        var hintExpected = QueueFoldCache.Compose([], null, "hint", "\e[2m", 40, 0);
        var hintActual = new QueueFoldCache().Refresh([], null, "hint", "\e[2m", 40, 0);
        Assert.Equal(hintExpected.Rows, hintActual.Rows);
    }
}
