using System.Threading.Channels;
using Sancho.Console.Audio;
using Xunit;

namespace Sancho.Tests;

public sealed class StreamFanOutTests
{
    [Fact]
    public async Task EachSubscriberGetsOneCopy()
    {
        var first = Channel.CreateUnbounded<byte[]>();
        var second = Channel.CreateUnbounded<byte[]>();
        var fanOut = new StreamFanOut();
        fanOut.Subscribe("first", first.Writer);
        fanOut.Subscribe("second", second.Writer);
        var chunk = new byte[] { 1, 2, 3 };

        fanOut.Publish(chunk);

        Assert.Same(chunk, await first.Reader.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Same(chunk, await second.Reader.ReadAsync(TestContext.Current.CancellationToken));
        Assert.False(first.Reader.TryRead(out _));
        Assert.False(second.Reader.TryRead(out _));
    }

    [Fact]
    public async Task SubscriberAddedDuringCaptureReceivesSubsequentChunks()
    {
        var first = Channel.CreateUnbounded<byte[]>();
        var added = Channel.CreateUnbounded<byte[]>();
        var fanOut = new StreamFanOut();
        fanOut.Subscribe("first", first.Writer);
        var before = new byte[] { 1 };
        fanOut.Publish(before);

        fanOut.Subscribe("added", added.Writer);
        var after = new byte[] { 2 };
        fanOut.Publish(after);

        Assert.Same(before, await first.Reader.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Same(after, await first.Reader.ReadAsync(TestContext.Current.CancellationToken));
        Assert.Same(after, await added.Reader.ReadAsync(TestContext.Current.CancellationToken));
        Assert.False(added.Reader.TryRead(out _));
    }

    [Fact]
    public async Task PhysicalMeterMovesForMutedSpeech()
    {
        var physical = Channel.CreateUnbounded<byte[]>();
        var gated = Channel.CreateUnbounded<byte[]>();
        var monitor = new AudioLevelMonitor();
        var mute = new StreamMute();
        mute.Toggle();
        var signal = Enumerable.Repeat((byte)0, 4800).ToArray();
        for (var index = 0; index < signal.Length; index += 2)
        {
            signal[index] = 0xFF;
            signal[index + 1] = 0x7F;
        }

        new LevelTrackedWriter(physical.Writer, monitor).TryWrite(signal);
        mute.Forward(signal, gated.Writer);

        Assert.True(monitor.Level > 0.5);
        var suppressed = await gated.Reader.ReadAsync(TestContext.Current.CancellationToken);
        Assert.All(suppressed, sample => Assert.Equal(0, sample));
        Assert.False(gated.Reader.TryRead(out _));
    }

    [Fact]
    public async Task UnsubscribeStopsFutureChunks()
    {
        var channel = Channel.CreateUnbounded<byte[]>();
        var fanOut = new StreamFanOut();
        fanOut.Subscribe("agent", channel.Writer);
        fanOut.Unsubscribe("agent");

        fanOut.Publish([4, 5]);

        Assert.False(channel.Reader.TryRead(out _));
    }

    [Fact]
    public async Task FullBufferDropsOldestChunkAndCountsIt()
    {
        var buffer = new AgentStreamBuffer(capacity: 2);
        buffer.Writer.TryWrite([1]);
        buffer.Writer.TryWrite([2]);
        buffer.Writer.TryWrite([3]);
        buffer.Complete();

        var chunks = new List<byte[]>();
        await foreach (var chunk in buffer.ReadAllAsync(TestContext.Current.CancellationToken))
            chunks.Add(chunk);

        Assert.Equal(new byte[] { 2 }, chunks[0]);
        Assert.Equal(new byte[] { 3 }, chunks[1]);
        Assert.Equal(1, buffer.DroppedChunks);
    }

    [Fact]
    public async Task AbortDiscardsBufferedAudio()
    {
        var buffer = new AgentStreamBuffer(capacity: 2);
        buffer.Writer.TryWrite([1]);
        buffer.Abort();

        var chunks = new List<byte[]>();
        try
        {
            await foreach (var chunk in buffer.ReadAllAsync(TestContext.Current.CancellationToken))
                chunks.Add(chunk);
        }
        catch (OperationCanceledException)
        {
            // Abort signals the consumer to stop without a final VAD flush.
        }

        Assert.Empty(chunks);
    }
}
