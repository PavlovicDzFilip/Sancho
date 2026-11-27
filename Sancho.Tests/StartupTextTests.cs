using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

public class StartupTextTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void AllModeCombinationsAnnounceTypedInput(bool notes, bool meeting)
    {
        var lines = StartupText.For(notes, meeting, "sancho-notes-2026-11-27.md");
        var text = string.Join("\n", lines);

        Assert.Contains(StartupText.TypedHint, text);
        Assert.Contains("Enter", text);
        Assert.Contains("Esc", text);
        if (notes)
            Assert.Contains("sancho-notes-2026-11-27.md", text);
        if (meeting)
            Assert.Contains("Me/Others", text);
    }
}
