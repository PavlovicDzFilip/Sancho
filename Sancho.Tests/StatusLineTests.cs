using Sancho.Speech;
using Sancho.UI;

namespace Sancho.Tests;

public class StatusLineTests
{
    [Fact]
    public void DownloadText_KnownTotal_ShowsTheFileAndPercent()
    {
        var download = new ModelDownload("small.en-decoder.int8.onnx", 2, 4, 370, 1000);

        Assert.Equal("downloading speech model 2/4 37%", StatusLine.DownloadText(download));
    }

    [Fact]
    public void DownloadText_ZeroReceived_ShowsZeroPercent()
    {
        var download = new ModelDownload("small.en-encoder.int8.onnx", 1, 4, 0, 1000);

        Assert.Equal("downloading speech model 1/4 0%", StatusLine.DownloadText(download));
    }

    [Theory]
    [InlineData(null)]
    [InlineData(0L)]
    public void DownloadText_UnknownTotal_DropsThePercent(long? totalBytes)
    {
        var download = new ModelDownload("silero_vad.onnx", 4, 4, 512, totalBytes);

        Assert.Equal("downloading speech model 4/4", StatusLine.DownloadText(download));
    }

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
