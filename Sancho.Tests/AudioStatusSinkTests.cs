using Sancho.Console.Audio;
using Xunit;

namespace Sancho.Tests;

public sealed class AudioStatusSinkTests
{
    [Fact]
    public void DisplayAdapterAppendsCaptureStatusToWorkspaceHistory()
    {
        using var output = new StringWriter();
        using var display = new Sancho.Console.Display(
            output, () => (80, 24), Sancho.Console.OutputMode.Plain, () => false);
        IAudioStatusSink sink = new Sancho.Console.DisplayAudioStatus(display);

        sink.Write("microphone ready");

        Assert.Contains("microphone ready", output.ToString());
    }
}
