using Sancho.Console;
using Spectre.Console;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// SGR-to-Spectre translation as the user sees it: the app's exact colours and
/// emphasis survive, mixed runs keep their own styles, and unknown sequences
/// are stripped rather than shown.
/// </summary>
public class StyledTextTests
{
    [Fact]
    public void PlainTextHasNoStyle()
    {
        var run = Assert.Single(StyledText.Parse("hello"));

        Assert.Equal("hello", run.Text);
        Assert.Equal(Style.Plain, run.Style);
    }

    [Fact]
    public void ResetClearsStyle()
    {
        var runs = StyledText.Parse("\e[31mred\e[0mplain");

        Assert.Equal(2, runs.Count);
        Assert.Equal("red", runs[0].Text);
        Assert.Equal("plain", runs[1].Text);
        Assert.Equal(Style.Plain, runs[1].Style);
    }

    [Fact]
    public void MeAndOthersStayDistinctColours()
    {
        var me = ParseStyle("36");
        var others = ParseStyle("35");

        Assert.Equal(Color.FromInt32(6), me.Foreground);
        Assert.Equal(Color.FromInt32(5), others.Foreground);
        Assert.NotEqual(me.Foreground, others.Foreground);
    }

    [Fact]
    public void ClaudeOrangeAndDimGreySurvive()
    {
        Assert.Equal(Color.FromInt32(214), ParseStyle("38;5;214").Foreground);
        Assert.Equal(Color.FromInt32(240), ParseStyle("38;5;240").Foreground);
    }

    [Fact]
    public void OkGreenWarnYellowAndErrorBoldRedSurvive()
    {
        Assert.Equal(Color.FromInt32(2), ParseStyle("32").Foreground);
        Assert.Equal(Color.FromInt32(3), ParseStyle("33").Foreground);

        var error = ParseStyle("1;31");
        Assert.Equal(Color.FromInt32(1), error.Foreground);
        Assert.True(error.Decoration.HasFlag(Decoration.Bold));
    }

    [Fact]
    public void MixedMeterRunsKeepEachStyle()
    {
        var runs = StyledText.Parse("\e[32m▁▂\e[0m▃▄");

        Assert.Equal(2, runs.Count);
        Assert.Equal("▁▂", runs[0].Text);
        Assert.Equal(Color.FromInt32(2), runs[0].Style.Foreground);
        Assert.Equal("▃▄", runs[1].Text);
        Assert.Equal(Style.Plain, runs[1].Style);
    }

    [Fact]
    public void UnknownSgrSequenceIsStrippedWithoutThrowing()
    {
        var runs = StyledText.Parse("\e[999mX");

        Assert.DoesNotContain(runs, run => run.Text.Contains('\e'));
        Assert.Contains(runs, run => run.Text == "X");
    }

    private static Style ParseStyle(string sgr)
        => StyledText.Parse($"\e[{sgr}mX")[0].Style;
}
