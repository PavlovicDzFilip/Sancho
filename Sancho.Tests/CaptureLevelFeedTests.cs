using System.Threading.Channels;
using Sancho.Console.Audio;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Pins the publish-boundary level feed: each stream's
/// <see cref="LevelTrackedWriter"/> updates that stream's
/// <see cref="AudioLevelMonitor"/> with the exact chunk it forwards to the
/// channel, so the meeting meters react to their own stream.
/// </summary>
public class CaptureLevelFeedTests
{
    private const int ChunkSamples = 2400; // 100 ms at 24 kHz

    private static byte[] SignalChunk(short amplitude = short.MaxValue)
    {
        var chunk = new byte[ChunkSamples * 2];
        for (var i = 0; i < ChunkSamples; i++)
        {
            chunk[i * 2] = (byte)(amplitude & 0xFF);
            chunk[i * 2 + 1] = (byte)((amplitude >> 8) & 0xFF);
        }

        return chunk;
    }

    [Fact]
    public void PublishedChunkFeedsTheMonitorAndReachesTheChannel()
    {
        var monitor = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var writer = new LevelTrackedWriter(channel.Writer, monitor);
        var chunk = SignalChunk();

        Assert.True(writer.TryWrite(chunk));

        Assert.True(monitor.Level > 0.5);
        Assert.True(channel.Reader.TryRead(out var received));
        Assert.Same(chunk, received);
    }

    [Fact]
    public void EachStreamFeedsOnlyItsOwnMonitor()
    {
        var micMonitor = new AudioLevelMonitor();
        var othersMonitor = new AudioLevelMonitor();
        var micWriter = new LevelTrackedWriter(Channel.CreateUnbounded<byte[]>().Writer, micMonitor);
        var othersWriter = new LevelTrackedWriter(Channel.CreateUnbounded<byte[]>().Writer, othersMonitor);

        micWriter.TryWrite(SignalChunk());

        Assert.True(micMonitor.Level > 0.5);
        Assert.Equal(0, othersMonitor.Level);

        var micLevel = micMonitor.Level;
        othersWriter.TryWrite(SignalChunk());

        Assert.True(othersMonitor.Level > 0.5);
        Assert.Equal(micLevel, micMonitor.Level);
    }

    [Fact]
    public void SilenceChunkLeavesTheMeterFlat()
    {
        var monitor = new AudioLevelMonitor();
        var writer = new LevelTrackedWriter(Channel.CreateUnbounded<byte[]>().Writer, monitor);
        var zero = new byte[ChunkSamples * 2];

        writer.TryWrite(SignalChunk());
        for (var i = 0; i < 100; i++)
            writer.TryWrite(zero);

        // The smoothed level decays below the -48 dB silence threshold.
        Assert.True(monitor.Level < 0.004);
    }

    [Fact]
    public void MonitorUpdatesBeforeTheChunkIsPublished()
    {
        var monitor = new AudioLevelMonitor();
        var probe = new LevelProbeWriter(monitor, accept: true);
        var writer = new LevelTrackedWriter(probe, monitor);

        Assert.True(writer.TryWrite(SignalChunk()));

        Assert.True(probe.LevelAtWrite > 0.5);
    }

    [Fact]
    public void MeterUpdatesEvenWhenTheWriteIsDropped()
    {
        var monitor = new AudioLevelMonitor();
        var probe = new LevelProbeWriter(monitor, accept: false);
        var writer = new LevelTrackedWriter(probe, monitor);

        Assert.False(writer.TryWrite(SignalChunk()));

        Assert.True(monitor.Level > 0.5);
    }

    /// <summary>Inner writer that records the monitor level it observed on write.</summary>
    private sealed class LevelProbeWriter(AudioLevelMonitor monitor, bool accept) : ChannelWriter<byte[]>
    {
        public double LevelAtWrite { get; private set; } = double.NaN;

        public override bool TryWrite(byte[] item)
        {
            LevelAtWrite = monitor.Level;
            return accept;
        }

        public override bool TryComplete(Exception? error = null) => true;

        public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default)
            => ValueTask.FromResult(true);
    }
}
