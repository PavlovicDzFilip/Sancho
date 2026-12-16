using Sancho.UI;

namespace Sancho.Tests;

public class HelpPanelTests
{
    [Fact]
    public void Lines_EveryShortcut_HasARowWithItsKeysAndLabel()
    {
        foreach (var shortcut in Shortcuts.All)
        {
            Assert.Contains(
                HelpPanel.Lines,
                line => line.StartsWith(shortcut.Keys, StringComparison.Ordinal) && line.EndsWith(shortcut.Label, StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Lines_LastRow_ExplainsShellCommands()
    {
        var last = HelpPanel.Lines.Last();

        Assert.StartsWith("!command", last);
        Assert.EndsWith("Run a shell command", last);
    }
}
