using System.Threading.Channels;

namespace Sancho.Console.Audio;

/// <summary>
/// Capture-channel writer that keeps paused audio out of the pipeline. While
/// running it forwards the real chunk; while paused it drops the chunk and
/// writes one shared empty heartbeat so the transcription loop keeps waking and
/// the bounded channel never accumulates paused speech (so resume cannot replay
/// it). It depends on neutral pause state, not on the display.
/// </summary>
internal sealed class PauseGatedWriter(ChannelWriter<byte[]> inner, InputPauseGate gate) : ChannelWriter<byte[]>
{
    private static readonly byte[] Heartbeat = Array.Empty<byte>();

    public override bool TryWrite(byte[] item)
        => inner.TryWrite(gate.IsPaused ? Heartbeat : item);

    public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default)
        => inner.WaitToWriteAsync(cancellationToken);

    public override ValueTask WriteAsync(byte[] item, CancellationToken cancellationToken = default)
        => inner.WriteAsync(gate.IsPaused ? Heartbeat : item, cancellationToken);

    public override bool TryComplete(Exception? error = null)
        => inner.TryComplete(error);
}
