using Sancho.Console;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The pure tool-call accumulator: one maximal run keeps the first call's name
/// and cleaned preview, counts every call, remembers any failure, and yields a
/// summary exactly once when it closes.
/// </summary>
public class ToolCallRunTests
{
    [Fact]
    public void OneUseYieldsCountOne()
    {
        var run = new ToolCallRun();
        run.AddUse("Bash", "ls -la");

        Assert.True(run.TryClose(out var summary));
        Assert.Equal("Bash", summary.Name);
        Assert.Equal("ls -la", summary.Preview);
        Assert.Equal(1, summary.UseCount);
        Assert.False(summary.Failed);
    }

    [Fact]
    public void TwoUsesKeepTheFirstDetailsAndCountTwo()
    {
        var run = new ToolCallRun();
        run.AddUse("Bash", "ls -la");
        run.AddUse("Read", "other/file.txt");

        run.TryClose(out var summary);

        Assert.Equal("Bash", summary.Name);
        Assert.Equal("ls -la", summary.Preview);
        Assert.Equal(2, summary.UseCount);
    }

    [Fact]
    public void FailedResultSetsTheMarkerAndCleanResultDoesNot()
    {
        var failed = new ToolCallRun();
        failed.AddUse("Bash", "false");
        failed.AddResult(false);
        failed.AddResult(true);
        failed.TryClose(out var failedSummary);
        Assert.True(failedSummary.Failed);

        var clean = new ToolCallRun();
        clean.AddUse("Bash", "true");
        clean.AddResult(false);
        clean.TryClose(out var cleanSummary);
        Assert.False(cleanSummary.Failed);
    }

    [Fact]
    public void ResultBeforeAnyUseIsIgnored()
    {
        var run = new ToolCallRun();
        run.AddResult(true);

        Assert.False(run.TryClose(out _));
    }

    [Fact]
    public void TryCloseYieldsOnceAndEmpties()
    {
        var run = new ToolCallRun();
        run.AddUse("Bash", "ls");

        Assert.True(run.TryClose(out _));
        Assert.False(run.TryClose(out _));
    }

    [Fact]
    public void DiscardEmptiesWithoutSummary()
    {
        var run = new ToolCallRun();
        run.AddUse("Bash", "ls");
        run.AddResult(true);

        run.Discard();

        Assert.False(run.TryClose(out _));
    }

    [Theory]
    [InlineData("a\r\nb\tc", "a b c")]
    [InlineData("  leading and trailing  ", "leading and trailing")]
    [InlineData("multi   space\n\nrun", "multi space run")]
    [InlineData("\u0007bell\u0000nul", "bell nul")]
    [InlineData("\e[31mred\e[0m text", "red text")]
    [InlineData("   \n\t ", "")]
    [InlineData("", "")]
    public void PreviewCleaningCollapsesToOneVisibleLine(string raw, string expected)
    {
        var run = new ToolCallRun();
        run.AddUse("Bash", raw);

        run.TryClose(out var summary);

        Assert.Equal(expected, summary.Preview);
    }
}
