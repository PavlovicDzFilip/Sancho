using Sancho.UI;

namespace Sancho.Tests;

public class StatusLineTests
{
    [Theory]
    [InlineData(0f, "░░░░░░░░")]
    [InlineData(1f, "████████")]
    [InlineData(0.001f, "░░░░░░░░")]
    [InlineData(0.1f, "█████░░░")]
    [InlineData(2f, "████████")]
    public void Meter_Levels_LightTheExpectedCells(float level, string expected)
    {
        Assert.Equal(expected, StatusLine.Meter(level));
    }
}
