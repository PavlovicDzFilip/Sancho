using Sancho.UI;
using Terminal.Gui.Input;

namespace Sancho.Tests;

public class ShortcutsTests
{
    [Fact]
    public void All_Keys_AreDistinct()
    {
        var keys = Shortcuts.All.SelectMany(shortcut => shortcut.Actions).Select(action => action.Key);

        Assert.Distinct(keys);
    }

    [Fact]
    public void TryFind_PlainLetter_ReturnsFalse()
    {
        var found = Shortcuts.TryFind(Key.A, out var run);

        Assert.False(found);
        Assert.Null(run);
    }
}
