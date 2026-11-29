using Sancho.Console;
using Xunit;

namespace Sancho.Tests;

/// <summary>Tab cycles the three panes and starts on the input row.</summary>
public class FocusTests
{
    [Fact]
    public void TabCyclesSidebarChatInput()
    {
        var focus = new Focus();
        Assert.Equal(FocusPane.Input, focus.Current);
        Assert.Equal(FocusPane.Sidebar, focus.Cycle());
        Assert.Equal(FocusPane.Chat, focus.Cycle());
        Assert.Equal(FocusPane.Input, focus.Cycle());
    }

    [Fact]
    public void InputNeverConsumesTab()
    {
        var focus = new Focus();
        Assert.Equal(FocusPane.Input, focus.Current);
        Assert.NotEqual(FocusPane.Input, focus.Cycle());
    }

    [Fact]
    public void EveryFocusPaneIsCycled()
    {
        // New panes must be handled in Focus.Cycle; this pin fails if one is added
        // without updating the cycle (the switch's discard would hide it otherwise).
        var panes = Enum.GetValues<FocusPane>().OrderBy(pane => pane).ToArray();
        var expected = new[] { FocusPane.Sidebar, FocusPane.Chat, FocusPane.Input }
            .OrderBy(pane => pane)
            .ToArray();
        Assert.Equal(expected, panes);
    }
}
