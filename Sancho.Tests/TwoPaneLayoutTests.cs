using Sancho.Console;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The pure geometry: a fixed 1/4 sidebar, the main column split chat → meters →
/// status → separator → queue → input, the legend pinned to the sidebar bottom,
/// and a too-small case below 80×24 or when the legend cannot fit.
/// </summary>
public class TwoPaneLayoutTests
{
    private static PaneLayout At(int width, int height, int legendLineCount = 4) =>
        Assert.IsType<PaneLayout>(Layout.Compute(width, height, legendLineCount));

    [Fact]
    public void PaneLayoutShowsSidebarChatMetersStatusSeparatorQueueAndInput()
    {
        var pane = At(80, 24);
        foreach (var rect in new[]
                 {
                     pane.Sidebar, pane.Chat, pane.Meters, pane.Status,
                     pane.Separator, pane.Queue, pane.Input,
                 })
        {
            Assert.True(rect.Width > 0, $"empty width: {rect}");
            Assert.True(rect.Height > 0, $"empty height: {rect}");
        }
    }

    [Fact]
    public void SidebarIsOneQuarterOfTheWidth()
    {
        var pane = At(80, 24);
        Assert.Equal(20, pane.Sidebar.Width);
        Assert.Equal(0, pane.Sidebar.Left);
        // The divider is the first main column.
        Assert.Equal(20, pane.Divider.Left);
        Assert.Equal(1, pane.Divider.Width);
        Assert.Equal(21, pane.Chat.Left);
        Assert.Equal(59, pane.Chat.Width);
    }

    [Fact]
    public void PaneOrderIsChatMetersStatusQueueInput()
    {
        var pane = At(80, 24);
        Assert.Equal(0, pane.Chat.Top);
        Assert.Equal(pane.Chat.Top + pane.Chat.Height, pane.Meters.Top);
        Assert.Equal(pane.Meters.Top + 1, pane.Status.Top);
        Assert.Equal(pane.Status.Top + 1, pane.Separator.Top);
        Assert.Equal(pane.Separator.Top + 1, pane.Queue.Top);
        Assert.Equal(pane.Queue.Top + pane.Queue.Height, pane.Input.Top);
        Assert.Equal(23, pane.Input.Top); // the last row
        Assert.Equal(16, pane.Chat.Height);
    }

    [Fact]
    public void LegendIsPinnedToSidebarBottom()
    {
        var pane = At(80, 24, legendLineCount: 4);
        Assert.Equal(0, pane.Legend.Left);
        Assert.Equal(pane.Sidebar.Width, pane.Legend.Width);
        Assert.Equal(4, pane.Legend.Height);
        Assert.Equal(pane.Sidebar.Height - 4, pane.Legend.Top);
    }

    [Fact]
    public void MinimumSupportedSizeIsEightyByTwentyFour()
    {
        Assert.IsType<PaneLayout>(Layout.Compute(80, 24, legendLineCount: 4));
    }

    [Fact]
    public void TooSmallBelowMinimum()
    {
        Assert.IsType<TooSmall>(Layout.Compute(79, 30, legendLineCount: 4));
        Assert.IsType<TooSmall>(Layout.Compute(120, 23, legendLineCount: 4));
    }

    [Fact]
    public void TooSmallWhenLegendCannotFit()
    {
        Assert.IsType<TooSmall>(Layout.Compute(120, 10, legendLineCount: 10));
    }

    [Fact]
    public void LargerTerminalRestoresPaneMode()
    {
        Assert.IsType<TooSmall>(Layout.Compute(70, 30, legendLineCount: 4));
        Assert.IsType<PaneLayout>(Layout.Compute(120, 40, legendLineCount: 4));
    }

    [Fact]
    public void EveryLayoutSubtypeIsComposedWithoutThrowing()
    {
        // Pinning the concrete subtype set makes a new Layout case fail here,
        // where the compiler cannot prove exhaustiveness over an abstract base.
        var subtypes = typeof(Layout).Assembly.GetTypes()
            .Where(t => t.IsSubclassOf(typeof(Layout)) && !t.IsAbstract)
            .Select(t => t.Name)
            .OrderBy(name => name)
            .ToArray();
        Assert.Equal(new[] { "PaneLayout", "TooSmall" }, subtypes);

        var state = new WorkspaceState { Legend = WorkspaceFrame.ComposeLegend(false, true) };
        Assert.NotEmpty(WorkspaceFrame.Compose(state, Layout.Compute(120, 40, 4)));
        Assert.NotEmpty(WorkspaceFrame.Compose(state, Layout.Compute(70, 30, 4)));
    }
}
