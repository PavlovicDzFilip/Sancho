using System.Threading.Channels;

namespace Sancho.Console.Audio;

internal sealed class LevelTrackedWriter(ChannelWriter<byte[]> inner, AudioLevelMonitor monitor)
    : ChannelWriter<byte[]>
{
    public override bool TryWrite(byte[] item)
    {
        monitor.Update(item);
        return inner.TryWrite(item);
    }

    public override ValueTask WriteAsync(byte[] item, CancellationToken cancellationToken = default)
    {
        monitor.Update(item);
        return inner.WriteAsync(item, cancellationToken);
    }

    public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default)
        => inner.WaitToWriteAsync(cancellationToken);

    public override bool TryComplete(Exception? error = null) => inner.TryComplete(error);
}