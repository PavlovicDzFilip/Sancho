using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Audio;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Both capture adapters feed every captured chunk through the same mute gate.
/// While muted the meter stays still and only the silence budget is written;
/// the ungated stream (system audio) keeps forwarding.
/// </summary>
public class MicrophoneMuteCaptureTests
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

    private static FfmpegAudioSource Ffmpeg(MicrophoneMute? mute)
        => new("🎤 test", ["-f", "x"], fallbackInputArgs: null,
            NullLogger<FfmpegAudioSource>.Instance, new Display(), mute);

    private static List<byte[]> Drain(ChannelReader<byte[]> reader)
    {
        var written = new List<byte[]>();
        while (reader.TryRead(out var chunk))
            written.Add(chunk);
        return written;
    }

    [Fact]
    public void MutedFfmpegChunkDoesNotMoveMeterOrForwardSignal()
    {
        var mute = new MicrophoneMute();
        mute.Toggle();
        var monitor = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var writer = new LevelTrackedWriter(channel.Writer, monitor);
        var buffer = Signal(ChunkBytes);

        Ffmpeg(mute).HandleChunk(writer, buffer, buffer.Length);

        Assert.Equal(0, monitor.Level);
        var written = Drain(channel.Reader);
        Assert.All(written, chunk => Assert.All(chunk, b => Assert.Equal(0, b)));
        Assert.DoesNotContain(written, chunk => chunk.SequenceEqual(buffer));
    }

    [Fact]
    public void UnmutedFfmpegChunkForwardsLiveAudioAndMovesMeter()
    {
        var monitor = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var writer = new LevelTrackedWriter(channel.Writer, monitor);
        var buffer = Signal(ChunkBytes);

        Ffmpeg(new MicrophoneMute()).HandleChunk(writer, buffer, buffer.Length);

        Assert.True(monitor.Level > 0.5);
        Assert.True(channel.Reader.TryRead(out var received));
        Assert.Equal(buffer, received);
    }

    [Fact]
    public void MutedMicrophoneChunkDoesNotMoveMeterOrForwardSignal()
    {
        var mute = new MicrophoneMute();
        mute.Toggle();
        var monitor = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var writer = new LevelTrackedWriter(channel.Writer, monitor);
        var buffer = Signal(ChunkBytes);
        var source = new MicrophoneAudioSource(
            0, "test", NullLogger<MicrophoneAudioSource>.Instance, new Display(), mute);

        source.HandleChunk(writer, buffer, buffer.Length);

        Assert.Equal(0, monitor.Level);
        var written = Drain(channel.Reader);
        Assert.All(written, chunk => Assert.All(chunk, b => Assert.Equal(0, b)));
        Assert.DoesNotContain(written, chunk => chunk.SequenceEqual(buffer));
    }

    [Fact]
    public void MuteFlushSumsExactlyAcrossIrregularFfmpegReads()
    {
        var mute = new MicrophoneMute();
        mute.Toggle();
        var channel = Channel.CreateUnbounded<byte[]>();
        var source = Ffmpeg(mute);
        var buffer = Signal(7000); // large enough for every read below
        var sizes = new[] { 137, 4096, 4800, 999, 6000, 2400, 1 };
        var total = 0;
        var index = 0;

        while (total < MicrophoneMute.FlushBytes)
        {
            source.HandleChunk(channel.Writer, buffer, sizes[index++ % sizes.Length]);
            foreach (var chunk in Drain(channel.Reader))
            {
                Assert.All(chunk, b => Assert.Equal(0, b));
                total += chunk.Length;
            }
        }

        Assert.Equal(MicrophoneMute.FlushBytes, total);
        Assert.DoesNotContain(Drain(channel.Reader), chunk => chunk.SequenceEqual(buffer));
    }

    [Fact]
    public void MicMuteDoesNotGateAnUngatedStream()
    {
        var mute = new MicrophoneMute();
        mute.Toggle();
        var monitor = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var writer = new LevelTrackedWriter(channel.Writer, monitor);
        var buffer = Signal(ChunkBytes);

        Ffmpeg(mute: null).HandleChunk(writer, buffer, buffer.Length);

        Assert.True(monitor.Level > 0.5);
        Assert.True(channel.Reader.TryRead(out var received));
        Assert.Equal(buffer, received);
    }
}
