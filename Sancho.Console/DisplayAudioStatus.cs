using Sancho.Console.Audio;

namespace Sancho.Console;

internal sealed class DisplayAudioStatus(Display display) : IAudioStatusSink
{
    public void SetMicrophone(string? name) => display.SetAudioDevice(true, name);
    public void SetSystemOutput(string? name) => display.SetAudioDevice(false, name);
}
