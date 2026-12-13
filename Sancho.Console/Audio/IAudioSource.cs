using System.Threading.Channels;

namespace Sancho.Console.Audio;

public interface IAudioSource
{
    Task CaptureAsync(ChannelWriter<byte[]> writer, CancellationToken cancellationToken = default);
}

public interface ICaptureReadiness
{
    Task CaptureReady { get; }
}