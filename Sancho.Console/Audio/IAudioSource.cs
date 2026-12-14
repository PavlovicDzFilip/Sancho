using System.Threading.Channels;

namespace Sancho.Console.Audio;

public interface IAudioSource
{
    string Name { get; }
    Task CaptureAsync(ChannelWriter<byte[]> writer, CancellationToken cancellationToken = default);
}
