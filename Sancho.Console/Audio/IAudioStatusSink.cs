namespace Sancho.Console.Audio;

public interface IAudioStatusSink
{
    void SetMicrophone(string? name);
    void SetSystemOutput(string? name);
}