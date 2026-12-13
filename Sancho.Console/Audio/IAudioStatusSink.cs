namespace Sancho.Console.Audio;

/// <summary>Tracks devices currently delivering audio.</summary>
public interface IAudioStatusSink
{
    void SetMicrophone(string? name);
    void SetSystemOutput(string? name);
}
