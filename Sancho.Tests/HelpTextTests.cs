using Sancho.Console.Cli;
using Xunit;

namespace Sancho.Tests;

public class HelpTextTests
{
    [Fact]
    public void DocumentsThePauseShortcut()
    {
        Assert.Contains("F2", HelpText.Body);
        Assert.Contains("Pause", HelpText.Body, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("paused", HelpText.Body, StringComparison.OrdinalIgnoreCase);
    }
}
