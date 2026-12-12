using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Sancho.Console.Audio;

/// <summary>A bounded per-agent audio stream that drops its oldest chunk under load.</summary>
internal sealed class AgentStreamBuffer(int capacity, Sancho.Console.Transcription.TranscriptionStreamMetrics? metrics = null)
{
    private readonly object _gate = new();
    private readonly CancellationTokenSource _abort = new();
    private readonly Channel<byte[]> _channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(capacity)
    {
        FullMode = BoundedChannelFullMode.Wait,
        SingleReader = true,
        SingleWriter = false,
    });
    private long _droppedChunks;

    internal long DroppedChunks => Interlocked.Read(ref _droppedChunks);

    internal ChannelWriter<byte[]> Writer => new BufferWriter(this);

    internal async IAsyncEnumerable<byte[]> ReadAllAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _abort.Token);
        await foreach (var chunk in _channel.Reader.ReadAllAsync(linked.Token))
        {
            metrics?.ChunkConsumed();
            yield return chunk;
        }
    }

    internal void Complete() => _channel.Writer.TryComplete();

    internal void Abort()
    {
        _abort.Cancel();
        lock (_gate)
        {
                while (_channel.Reader.TryRead(out _))
            {
                    metrics?.ChunkConsumed();
            }
            _channel.Writer.TryComplete();
        }
    }

    private bool TryWrite(byte[] chunk)
    {
        lock (_gate)
        {
            // Account before publishing: the consumer can read as soon as the
            // channel accepts the chunk, without racing a later increment.
            metrics?.ChunkQueued();
            if (_channel.Writer.TryWrite(chunk))
                return true;
            metrics?.ChunkConsumed();
            if (!_channel.Reader.TryRead(out _))
                return false;
            Interlocked.Increment(ref _droppedChunks);
            metrics?.AddDroppedChunks();
            metrics?.ChunkConsumed();
            metrics?.ChunkQueued();
            if (!_channel.Writer.TryWrite(chunk))
            {
                metrics?.ChunkConsumed();
                return false;
            }
            // The queue count already includes this newly published chunk.
            return true;
        }
    }

    private sealed class BufferWriter(AgentStreamBuffer buffer) : ChannelWriter<byte[]>
    {
        public override bool TryWrite(byte[] item) => buffer.TryWrite(item);
        public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult(true);
        public override bool TryComplete(Exception? error = null)
        {
            buffer.Complete();
            return true;
        }
    }
}
