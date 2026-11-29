using System.Threading.Channels;
using Sancho.Console.Audio;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Mute is an audio-source decorator: it gates the microphone stream before it
/// reaches the publish boundary, while metering stays at the writer. The
/// decorator proxies disposal, and an unwrapped loopback source stays live.
/// </summary>
public class MutedAudioSourceTests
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
    public async Task MutedChunkDoesNotMoveMeterOrForwardSignal()
    {
        var mute = new MicrophoneMute();
        mute.Toggle();
        var monitor = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var buffer = Signal(ChunkBytes);
        var source = new MutedAudioSource(new ScriptedSource(w => w.TryWrite(buffer)), mute);

        await source.CaptureAsync(
            new LevelTrackedWriter(channel.Writer, monitor), TestContext.Current.CancellationToken);

        Assert.Equal(0, monitor.Level);
        var written = Drain(channel.Reader);
        Assert.All(written, chunk => Assert.All(chunk, b => Assert.Equal(0, b)));
        Assert.DoesNotContain(written, chunk => chunk.SequenceEqual(buffer));
    }

    [Fact]
    public async Task UnmutedChunkForwardsLiveAudioAndMovesMeter()
    {
        var monitor = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var buffer = Signal(ChunkBytes);
        var source = new MutedAudioSource(
            new ScriptedSource(w => w.TryWrite(buffer)), new MicrophoneMute());

        await source.CaptureAsync(
            new LevelTrackedWriter(channel.Writer, monitor), TestContext.Current.CancellationToken);

        Assert.True(monitor.Level > 0.5);
        Assert.True(channel.Reader.TryRead(out var received));
        Assert.Equal(buffer, received);
    }

    [Fact]
    public async Task MuteFlushSumsExactlyAcrossIrregularChunks()
    {
        var mute = new MicrophoneMute();
        mute.Toggle();
        var channel = Channel.CreateUnbounded<byte[]>();
        var sizes = new[] { 137, 4096, 4800, 999, 6000, 2400, 1 };
        var chunks = new List<byte[]>();
        var capturedBytes = 0;
        var index = 0;
        while (capturedBytes <= MicrophoneMute.FlushBytes)
        {
            var size = sizes[index++ % sizes.Length];
            chunks.Add(Signal(size));
            capturedBytes += size;
        }

        var source = new MutedAudioSource(
            new ScriptedSource(w =>
            {
                foreach (var chunk in chunks)
                    w.TryWrite(chunk);
            }),
            mute);

        await source.CaptureAsync(channel.Writer, TestContext.Current.CancellationToken);

        var written = Drain(channel.Reader);
        Assert.Equal(MicrophoneMute.FlushBytes, written.Sum(c => c.Length));
        Assert.All(written, chunk => Assert.All(chunk, b => Assert.Equal(0, b)));
    }

    [Fact]
    public async Task FastUnmuteDischargesTheGapThenForwardsTheLiveChunk()
    {
        var mute = new MicrophoneMute();
        var monitor = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var pre = Signal(ChunkBytes);
        var during = Signal(ChunkBytes);
        var post = Signal(ChunkBytes);
        var source = new MutedAudioSource(new ScriptedSource(w =>
        {
            w.TryWrite(pre);    // live audio before the press
            mute.Toggle();      // mute
            w.TryWrite(during); // becomes the start of the silence budget
            mute.Toggle();      // unmute
            w.TryWrite(post);   // discharge the rest of the gap, then live
        }), mute);

        await source.CaptureAsync(
            new LevelTrackedWriter(channel.Writer, monitor), TestContext.Current.CancellationToken);

        var written = Drain(channel.Reader);
        Assert.True(written.Count >= 3);
        Assert.Same(pre, written[0]);
        Assert.Same(post, written[^1]);

        var middle = written[1..^1];
        Assert.All(middle, chunk => Assert.All(chunk, b => Assert.Equal(0, b)));
        Assert.Equal(MicrophoneMute.FlushBytes, middle.Sum(c => c.Length));
        Assert.Equal(1, written.Count(c => ReferenceEquals(c, post)));
        Assert.True(monitor.Level > 0.5, "the live post-unmute chunk must move the meter");
    }

    [Fact]
    public async Task LoopbackStaysLiveWhileTheMicIsMuted()
    {
        var mute = new MicrophoneMute();
        mute.Toggle();
        var monitor = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var buffer = Signal(ChunkBytes);
        // The loopback path is the raw source, never wrapped in MutedAudioSource.
        var loopback = new ScriptedSource(w => w.TryWrite(buffer));

        await loopback.CaptureAsync(
            new LevelTrackedWriter(channel.Writer, monitor), TestContext.Current.CancellationToken);

        Assert.True(monitor.Level > 0.5);
        Assert.True(channel.Reader.TryRead(out var received));
        Assert.Equal(buffer, received);
    }

    [Fact]
    public void DisposeForwardsToTheWrappedSource()
    {
        var inner = new ScriptedSource(_ => { });

        new MutedAudioSource(inner, new MicrophoneMute()).Dispose();

        Assert.True(inner.Disposed);
    }

    /// <summary>Fake source that performs the supplied writes inside <see cref="CaptureAsync"/>.</summary>
    private sealed class ScriptedSource(Action<ChannelWriter<byte[]>> write) : IAudioSource, IDisposable
    {
        public bool Disposed { get; private set; }

        public Task CaptureAsync(ChannelWriter<byte[]> writer, CancellationToken cancellationToken = default)
        {
            write(writer);
            writer.TryComplete();
            return Task.CompletedTask;
        }

        public void Dispose() => Disposed = true;
    }
}
