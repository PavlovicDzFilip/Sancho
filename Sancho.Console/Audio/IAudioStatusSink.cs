namespace Sancho.Console.Audio;

/// <summary>Receives short status messages from platform audio adapters.</summary>
public interface IAudioStatusSink
{
    void Write(string message);
}
