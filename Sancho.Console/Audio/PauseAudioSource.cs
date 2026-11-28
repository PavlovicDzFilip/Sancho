using System.Threading.Channels;

namespace Sancho.Console.Audio;

/// <summary>
/// Wraps an audio source and, while paused, replaces every captured chunk with
/// silence of exactly the same length. The pipeline keeps receiving ordinary
/// chunks — timing and framing are unchanged — so silence naturally ends any
/// utterance in progress and nothing spoken while paused is transcribed.
/// </summary>
internal sealed class PauseAudioSource(IAudioSource inner, Func<bool> isPaused) : IAudioSource
{
    public Task CaptureAsync(ChannelWriter<byte[]> writer, CancellationToken cancellationToken = default)
        => inner.CaptureAsync(new PauseWriter(writer, isPaused), cancellationToken);

    private sealed class PauseWriter(ChannelWriter<byte[]> inner, Func<bool> isPaused) : ChannelWriter<byte[]>
    {
        public override bool TryWrite(byte[] item)
            => inner.TryWrite(isPaused() ? new byte[item.Length] : item);

        public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default)
            => inner.WaitToWriteAsync(cancellationToken);

        public override ValueTask WriteAsync(byte[] item, CancellationToken cancellationToken = default)
            => inner.WriteAsync(isPaused() ? new byte[item.Length] : item, cancellationToken);

        public override bool TryComplete(Exception? error = null)
            => inner.TryComplete(error);
    }
}
