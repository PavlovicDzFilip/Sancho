using Sancho.Console;
using Xunit;

namespace Sancho.Tests;

public sealed class AudioStatusSinkTests
{
    [Fact]
    public void DeviceChangesUpdateStatusWithoutAnAgent()
    {
        using var output = new StringWriter();
        using var display = new Display(
            [], output, () => (100, 24), OutputMode.Interactive, () => true, showRoster: true);
        display.Start([]);
        var sink = new DisplayAudioStatus(display);
        sink.SetMicrophone("Headset");
        display.Refresh();
        Assert.Contains(display.LastFrame, row => row.Contains("Mic: Headset"));

        sink.SetSystemOutput("System output: Speakers");
        sink.SetMicrophone(null);
        display.Refresh();
        Assert.DoesNotContain(display.LastFrame, row => row.Contains("Headset"));
        Assert.Contains(display.LastFrame, row => row.Contains("Speakers"));
    }

    [Fact]
    public void DeviceChangesStayOutOfPlainHistory()
    {
        using var output = new StringWriter();
        using var display = new Display(output, () => (80, 24), OutputMode.Plain, () => false);
        new DisplayAudioStatus(display).SetMicrophone("Headset");
        Assert.DoesNotContain("Headset", output.ToString());
    }
}
