using System.Threading.Channels;

namespace Sancho.Console.Audio;

/// <summary>
/// Microphone capture decorator that passes every captured chunk through the
/// process-wide mute gate before it reaches the publish boundary. Capture
/// itself never stops. The wrapped source's lifetime belongs to the composition
/// root: this decorator proxies <see cref="Dispose"/> to it but does not own it.
/// </summary>
public sealed class MutedAudioSource(IAudioSource inner, MicrophoneMute mute)
    : IAudioSource, IDisposable
{
    public Task CaptureAsync(ChannelWriter<byte[]> writer, CancellationToken cancellationToken = default)
        => inner.CaptureAsync(new GatingWriter(writer, mute), cancellationToken);

    /// <summary>
    /// Proxies disposal to the wrapped source. The composition root owns the
    /// lifetime; the decorator only forwards so a single <c>using</c> releases it.
    /// </summary>
    public void Dispose() => (inner as IDisposable)?.Dispose();

    /// <summary>Applies the mute gate to each chunk before it reaches the capture channel.</summary>
    private sealed class GatingWriter(ChannelWriter<byte[]> innerWriter, MicrophoneMute mute)
        : ChannelWriter<byte[]>
    {
        public override bool TryWrite(byte[] item) => mute.Forward(item, innerWriter);

        // Capture publishes with TryWrite; the gate is synchronous, so the async
        // contract is satisfied without a separate path.
        public override ValueTask WriteAsync(byte[] item, CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            TryWrite(item);
            return default;
        }

        public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default)
            => innerWriter.WaitToWriteAsync(cancellationToken);

        public override bool TryComplete(Exception? error = null) => innerWriter.TryComplete(error);
    }
}
