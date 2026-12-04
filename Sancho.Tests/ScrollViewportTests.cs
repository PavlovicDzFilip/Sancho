using Sancho.Console;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The one scroll model shared by chat and queue: new output follows only at
/// the bottom, a scrolled-up view stays anchored when rows arrive, and trimming
/// or resizing clamps without losing the newest content.
/// </summary>
public class ScrollViewportTests
{
    private static string[] Rows(int count, int start = 0)
        => Enumerable.Range(start, count).Select(i => $"r{i}").ToArray();

    private static string[] Resolve(ScrollViewport viewport, string[] rows, int height)
        => viewport.Resolve(rows, height, () => "").ToArray();

    [Fact]
    public void NewOutputFollowsOnlyWhenAtTheBottom()
    {
        var viewport = new ScrollViewport();
        var rows = Rows(10);

        viewport.Sync(rows.Length, 4, 0, 0);
        Assert.True(viewport.Following);

        viewport.Sync(rows.Length + 1, 4, 1, 0);
        Assert.True(viewport.Following);
        Assert.Equal("r10", Resolve(viewport, Rows(11), 4)[^1]);
    }

    [Fact]
    public void ScrolledUpViewAnchorsTheSameRowsWhenOutputArrives()
    {
        var viewport = new ScrollViewport();
        var before = Rows(10);
        viewport.Sync(before.Length, 4, 0, 0);
        viewport.ScrollLine(ScrollDirection.Older);
        var anchored = Resolve(viewport, before, 4);

        var after = Rows(11);
        viewport.Sync(after.Length, 4, 1, 0);

        Assert.Equal(anchored, Resolve(viewport, after, 4));
    }

    [Fact]
    public void ScrollingToTheBottomResumesFollowing()
    {
        var viewport = new ScrollViewport();
        viewport.Sync(100, 10, 0, 0);
        viewport.ScrollPage(ScrollDirection.Older);
        Assert.False(viewport.Following);

        viewport.ScrollPage(ScrollDirection.Newer);
        Assert.True(viewport.Following);
    }

    [Fact]
    public void FollowingIsDerivedFromTheOffset()
    {
        var viewport = new ScrollViewport();
        viewport.Sync(100, 10, 0, 0);

        Assert.True(viewport.Following);
        viewport.ScrollLine(ScrollDirection.Older);
        Assert.False(viewport.Following);
        viewport.ScrollLine(ScrollDirection.Newer);
        Assert.True(viewport.Following);
    }

    [Fact]
    public void PageScrollMovesByOneViewport()
    {
        var viewport = new ScrollViewport();
        viewport.Sync(100, 10, 0, 0);

        viewport.ScrollPage(ScrollDirection.Older);

        Assert.Equal(9, viewport.ScrollFromBottom);
    }

    [Fact]
    public void ResizeClampsWithoutLosingNewestReachability()
    {
        var viewport = new ScrollViewport();
        viewport.Sync(100, 10, 0, 0);
        viewport.ScrollPage(ScrollDirection.Older);
        viewport.ScrollPage(ScrollDirection.Older);
        viewport.ScrollPage(ScrollDirection.Older);
        viewport.ScrollPage(ScrollDirection.Older);

        viewport.Sync(100, 20, 0, 0);
        Assert.True(viewport.ScrollFromBottom <= 80);

        viewport.ScrollPage(ScrollDirection.Newer);
        viewport.ScrollPage(ScrollDirection.Newer);
        viewport.ScrollPage(ScrollDirection.Newer);
        viewport.ScrollPage(ScrollDirection.Newer);
        viewport.ScrollPage(ScrollDirection.Newer);
        Assert.Equal("r99", Resolve(viewport, Rows(100), 20)[^1]);
    }

    [Fact]
    public void TrimmedHistoryClampsToRetainedContent()
    {
        var viewport = new ScrollViewport();
        viewport.Sync(100, 10, 0, 0);
        for (var i = 0; i < 12; i++)
            viewport.ScrollPage(ScrollDirection.Older);

        viewport.Sync(90, 10, 0, 10);

        Assert.True(viewport.ScrollFromBottom <= 80);
        Assert.Equal("r10", Resolve(viewport, Rows(90, start: 10), 10)[0]);
    }

    [Fact]
    public void ScrolledUpViewStaysAnchoredWhenHistoryIsAtCapacity()
    {
        const int capacity = 2000;
        var viewport = new ScrollViewport();
        var before = Rows(capacity);
        viewport.Sync(before.Length, 10, 0, 0);
        viewport.ScrollLine(ScrollDirection.Older);
        var anchored = Resolve(viewport, before, 10);

        // At capacity, one append and one front trim leave the total unchanged;
        // the explicit counts must still move the anchor by the appended row.
        var after = Rows(capacity, start: 1);
        viewport.Sync(after.Length, 10, appended: 1, trimmed: 1);

        Assert.Equal(anchored, Resolve(viewport, after, 10));
    }

    [Fact]
    public void FlagsAreFalseBeforeTheFirstSync()
    {
        var viewport = new ScrollViewport();

        Assert.False(viewport.HasOlderHidden);
        Assert.False(viewport.HasNewerHidden);
    }

    [Fact]
    public void EmptyChatHidesNothing()
    {
        var viewport = new ScrollViewport();
        viewport.Sync(0, 16, 0, 0);

        Assert.False(viewport.HasOlderHidden);
        Assert.False(viewport.HasNewerHidden);
    }

    [Fact]
    public void ChatThatFitsHidesNothing()
    {
        var viewport = new ScrollViewport();
        viewport.Sync(5, 16, 0, 0);

        Assert.False(viewport.HasOlderHidden);
        Assert.False(viewport.HasNewerHidden);
    }

    [Fact]
    public void ExactFitHidesNothing()
    {
        var viewport = new ScrollViewport();
        viewport.Sync(16, 16, 0, 0);
        viewport.ScrollLine(ScrollDirection.Older);

        Assert.False(viewport.HasOlderHidden);
        Assert.False(viewport.HasNewerHidden);
    }

    [Fact]
    public void FollowingLongerChatHidesOlderRowsOnly()
    {
        var viewport = new ScrollViewport();
        viewport.Sync(100, 16, 0, 0);

        Assert.True(viewport.HasOlderHidden);
        Assert.False(viewport.HasNewerHidden);
    }

    [Fact]
    public void OneLineUpHidesNewerAndKeepsOlder()
    {
        var viewport = new ScrollViewport();
        viewport.Sync(100, 16, 0, 0);
        viewport.ScrollLine(ScrollDirection.Older);

        Assert.True(viewport.HasOlderHidden);
        Assert.True(viewport.HasNewerHidden);
    }

    [Fact]
    public void OldestRowHidesNewerOnly()
    {
        var viewport = new ScrollViewport();
        viewport.Sync(100, 16, 0, 0);
        for (var i = 0; i < 6; i++)
            viewport.ScrollPage(ScrollDirection.Older);

        Assert.False(viewport.HasOlderHidden);
        Assert.True(viewport.HasNewerHidden);
    }

    [Fact]
    public void ReturningToTheBottomHidesOlderRowsOnly()
    {
        var viewport = new ScrollViewport();
        viewport.Sync(100, 16, 0, 0);
        viewport.ScrollPage(ScrollDirection.Older);
        Assert.True(viewport.HasNewerHidden);

        viewport.ScrollPage(ScrollDirection.Newer);

        Assert.True(viewport.HasOlderHidden);
        Assert.False(viewport.HasNewerHidden);
    }

    [Fact]
    public void TrimmedFrontRowsKeepTheCueThatStillApplies()
    {
        const int capacity = 2000;
        var viewport = new ScrollViewport();
        viewport.Sync(capacity, 16, 0, 0);
        Assert.True(viewport.HasOlderHidden);

        // One append and one front trim keep the total at capacity.
        viewport.Sync(capacity, 16, appended: 1, trimmed: 1);

        Assert.True(viewport.HasOlderHidden);
        Assert.False(viewport.HasNewerHidden);
    }
}
