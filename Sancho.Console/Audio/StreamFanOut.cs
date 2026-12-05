using System.Threading.Channels;

namespace Sancho.Console.Audio;

/// <summary>Copies each captured chunk to the currently subscribed agent streams.</summary>
internal sealed class StreamFanOut
{
    private readonly object _gate = new();
    private readonly Dictionary<string, ChannelWriter<byte[]>> _subscribers = new(StringComparer.Ordinal);

    internal void Subscribe(string agentId, ChannelWriter<byte[]> writer)
    {
        lock (_gate)
            _subscribers[agentId] = writer;
    }

    internal void Unsubscribe(string agentId)
    {
        lock (_gate)
            _subscribers.Remove(agentId);
    }

    internal void Complete()
    {
        ChannelWriter<byte[]>[] writers;
        lock (_gate)
        {
            writers = [.. _subscribers.Values];
            _subscribers.Clear();
        }

        foreach (var writer in writers)
            writer.TryComplete();
    }

    internal void Publish(byte[] chunk)
    {
        ChannelWriter<byte[]>[] writers;
        lock (_gate)
            writers = [.. _subscribers.Values];

        foreach (var writer in writers)
            writer.TryWrite(chunk);
    }
}
