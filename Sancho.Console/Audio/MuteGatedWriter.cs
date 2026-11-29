using System.Threading.Channels;

namespace Sancho.Console.Audio;

/// <summary>
/// Channel-writer decorator that passes every microphone chunk through the
/// process-wide mute gate before forwarding. It sits at the microphone publish
/// boundary, outside <see cref="LevelTrackedWriter"/>, so the meter sees the
/// gated stream (silence while muted) and never the suppressed speech. One
/// wrapper at the single mic call site keeps both capture backends plain.
/// </summary>
internal sealed class MuteGatedWriter(ChannelWriter<byte[]> inner, MicrophoneMute mute)
    : ChannelWriter<byte[]>
{
    public override bool TryWrite(byte[] item) => mute.Forward(item, inner);

    // Capture publishes with TryWrite; the gate is synchronous, so the async
    // contract is satisfied without a separate path.
    public override ValueTask WriteAsync(byte[] item, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TryWrite(item);
        return default;
    }

    public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default)
        => inner.WaitToWriteAsync(cancellationToken);

    public override bool TryComplete(Exception? error = null) => inner.TryComplete(error);
}
