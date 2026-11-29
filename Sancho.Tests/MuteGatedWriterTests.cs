using System.Threading.Channels;
using Sancho.Console.Audio;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The mute gate lives at the microphone publish boundary: a writer decorator
/// outside the level tracker, so muted speech is replaced by silence before the
/// meter sees it. The loopback stream is never wrapped, so <c>Others:</c> stays
/// live while the microphone is muted.
/// </summary>
public class MuteGatedWriterTests
{
    private const int ChunkBytes = 4800; // 100 ms at 24 kHz, PCM16 mono

    private static byte[] Signal(int bytes)
    {
        var chunk = new byte[bytes];
        for (var i = 0; i + 1 < bytes; i += 2)
        {
            chunk[i] = 0xFF;
            chunk[i + 1] = 0x7F;
        }

        return chunk;
    }

    private static List<byte[]> Drain(ChannelReader<byte[]> reader)
    {
        var written = new List<byte[]>();
        while (reader.TryRead(out var chunk))
            written.Add(chunk);
        return written;
    }

    [Fact]
    public void MutedChunkDoesNotMoveMeterOrForwardSignal()
    {
        var mute = new MicrophoneMute();
        mute.Toggle();
        var monitor = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var gated = new MuteGatedWriter(new LevelTrackedWriter(channel.Writer, monitor), mute);
        var buffer = Signal(ChunkBytes);

        gated.TryWrite(buffer);

        Assert.Equal(0, monitor.Level);
        var written = Drain(channel.Reader);
        Assert.All(written, chunk => Assert.All(chunk, b => Assert.Equal(0, b)));
        Assert.DoesNotContain(written, chunk => chunk.SequenceEqual(buffer));
    }

    [Fact]
    public void UnmutedChunkForwardsLiveAudioAndMovesMeter()
    {
        var monitor = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var gated = new MuteGatedWriter(
            new LevelTrackedWriter(channel.Writer, monitor), new MicrophoneMute());
        var buffer = Signal(ChunkBytes);

        gated.TryWrite(buffer);

        Assert.True(monitor.Level > 0.5);
        Assert.True(channel.Reader.TryRead(out var received));
        Assert.Equal(buffer, received);
    }

    [Fact]
    public void MuteFlushSumsExactlyAcrossIrregularReads()
    {
        var mute = new MicrophoneMute();
        mute.Toggle();
        var channel = Channel.CreateUnbounded<byte[]>();
        var gated = new MuteGatedWriter(channel.Writer, mute);
        var source = Signal(7000); // large enough for every read below
        var sizes = new[] { 137, 4096, 4800, 999, 6000, 2400, 1 };
        var total = 0;
        var index = 0;

        while (total < MicrophoneMute.FlushBytes)
        {
            var size = sizes[index++ % sizes.Length];
            gated.TryWrite(source.AsSpan(0, size).ToArray());
            foreach (var chunk in Drain(channel.Reader))
            {
                Assert.All(chunk, b => Assert.Equal(0, b));
                total += chunk.Length;
            }
        }

        Assert.Equal(MicrophoneMute.FlushBytes, total);
        Assert.DoesNotContain(Drain(channel.Reader), chunk => chunk.SequenceEqual(source));
    }

    [Fact]
    public void LoopbackIsNotGatedWhileTheMicIsMuted()
    {
        var mute = new MicrophoneMute();
        mute.Toggle();
        var monitor = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        // The loopback boundary is a bare level tracker — no mute decorator.
        var loopback = new LevelTrackedWriter(channel.Writer, monitor);
        var buffer = Signal(ChunkBytes);

        loopback.TryWrite(buffer);

        Assert.True(monitor.Level > 0.5);
        Assert.True(channel.Reader.TryRead(out var received));
        Assert.Equal(buffer, received);
    }
}
