using Sancho.Console;
using Xunit;

namespace Sancho.Tests;

public class WorkspaceHelpTests
{
    [Fact]
    public void InteractiveHelpListsControlsForTheDefaultMeetingCapture()
    {
        var text = string.Join('\n', WorkspaceHelp.Compose(keyboardAvailable: true));

        Assert.Contains("Ctrl+C", text);
        Assert.Contains("F2: mute mic", text);
        Assert.Contains("F3: mute Others", text);
        Assert.Contains("Type: message", text);
        Assert.Contains("!cmd: run locally", text);
        Assert.Contains("/cmd: agent command", text);
        Assert.DoesNotContain("--", text);
    }

    [Fact]
    public void RedirectedHelpExplainsThatInteractiveControlsAreUnavailable()
    {
        var text = string.Join('\n', WorkspaceHelp.Compose(keyboardAvailable: false));

        Assert.Contains("No interactive controls", text);
        Assert.DoesNotContain("F3", text);
        Assert.DoesNotContain("Type: message", text);
    }
}
