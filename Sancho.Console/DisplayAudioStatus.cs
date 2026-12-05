using Sancho.Console.Audio;

namespace Sancho.Console;

/// <summary>Routes audio adapter status to the workspace history.</summary>
internal sealed class DisplayAudioStatus(Display display) : IAudioStatusSink
{
    public void Write(string message) => display.History.AppendLine(message, Display.HistoryColor.Default);
}
