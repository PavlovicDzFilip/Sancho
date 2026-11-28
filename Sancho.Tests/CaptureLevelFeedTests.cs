using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Audio;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Pins the capture → level-tracker wiring: each adapter feeds its own
/// <see cref="AudioLevelMonitor"/> with the exact chunks it forwards to the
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
    public void LoopbackChunkMovesOthersMeterAndReachesChannel()
    {
        var monitor = new AudioLevelMonitor();
        var source = new LoopbackAudioSource(
            NullLogger<LoopbackAudioSource>.Instance, new Display(), monitor);
        var channel = Channel.CreateUnbounded<byte[]>();
        var chunk = SignalChunk();

        source.PublishChunk(channel.Writer, chunk);

        Assert.True(monitor.Level > 0.5);
        Assert.True(channel.Reader.TryRead(out var received));
        Assert.Equal(chunk, received);
    }

    [Fact]
    public void FfmpegChunkMovesTheLevelMonitorAndReachesChannel()
    {
        var monitor = new AudioLevelMonitor();
        var source = new FfmpegAudioSource(
            "🎤 test", ["-f", "x"], fallbackInputArgs: null,
            NullLogger<FfmpegAudioSource>.Instance, new Display(), monitor);
        var channel = Channel.CreateUnbounded<byte[]>();
        var buffer = SignalChunk();

        source.HandleChunk(channel.Writer, buffer, buffer.Length);

        Assert.True(monitor.Level > 0.5);
        Assert.True(channel.Reader.TryRead(out var received));
        Assert.Equal(buffer, received);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SilenceChunkLeavesTheMeterFlat(bool loopback)
    {
        var monitor = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var zero = new byte[ChunkSamples * 2];

        if (loopback)
        {
            var source = new LoopbackAudioSource(
                NullLogger<LoopbackAudioSource>.Instance, new Display(), monitor);
            source.PublishChunk(channel.Writer, SignalChunk());
            for (var i = 0; i < 100; i++)
                source.PublishChunk(channel.Writer, zero);
        }
        else
        {
            var source = new FfmpegAudioSource(
                "🎤 test", ["-f", "x"], fallbackInputArgs: null,
                NullLogger<FfmpegAudioSource>.Instance, new Display(), monitor);
            source.HandleChunk(channel.Writer, SignalChunk(), ChunkSamples * 2);
            for (var i = 0; i < 100; i++)
                source.HandleChunk(channel.Writer, zero, zero.Length);
        }

        // The smoothed level decays below the -48 dB silence threshold.
        Assert.True(monitor.Level < 0.004);
    }
}
