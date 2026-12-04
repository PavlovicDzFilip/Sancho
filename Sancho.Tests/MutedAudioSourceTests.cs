using System.Threading.Channels;
using Sancho.Console.Audio;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Mute is an audio-source decorator: it gates one stream before it reaches the
/// publish boundary, while metering stays at the writer. Each stream is gated
/// only by its own mute instance; the decorator proxies disposal.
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
        var mute = new StreamMute();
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
            new ScriptedSource(w => w.TryWrite(buffer)), new StreamMute());

        await source.CaptureAsync(
            new LevelTrackedWriter(channel.Writer, monitor), TestContext.Current.CancellationToken);

        Assert.True(monitor.Level > 0.5);
        Assert.True(channel.Reader.TryRead(out var received));
        Assert.Equal(buffer, received);
    }

    [Fact]
    public async Task MuteFlushSumsExactlyAcrossIrregularChunks()
    {
        var mute = new StreamMute();
        mute.Toggle();
        var channel = Channel.CreateUnbounded<byte[]>();
        var sizes = new[] { 137, 4096, 4800, 999, 6000, 2400, 1 };
        var chunks = new List<byte[]>();
        var capturedBytes = 0;
        var index = 0;
        while (capturedBytes <= StreamMute.FlushBytes)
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
        Assert.Equal(StreamMute.FlushBytes, written.Sum(c => c.Length));
        Assert.All(written, chunk => Assert.All(chunk, b => Assert.Equal(0, b)));
    }

    [Fact]
    public async Task FastUnmuteDischargesTheGapThenForwardsTheLiveChunk()
    {
        var mute = new StreamMute();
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
        Assert.Equal(StreamMute.FlushBytes, middle.Sum(c => c.Length));
        Assert.Equal(1, written.Count(c => ReferenceEquals(c, post)));
        Assert.True(monitor.Level > 0.5, "the live post-unmute chunk must move the meter");
    }

    [Fact]
    public async Task OthersStreamIsGatedOnlyByItsOwnMute()
    {
        var buffer = Signal(ChunkBytes);

        // A muted Others gate emits only silence and does not move its monitor.
        var mutedOthers = new StreamMute();
        mutedOthers.Toggle();
        var mutedMonitor = new AudioLevelMonitor();
        var mutedChannel = Channel.CreateUnbounded<byte[]>();
        var mutedSource = new MutedAudioSource(
            new ScriptedSource(w => w.TryWrite(buffer)), mutedOthers);

        await mutedSource.CaptureAsync(
            new LevelTrackedWriter(mutedChannel.Writer, mutedMonitor),
            TestContext.Current.CancellationToken);

        Assert.Equal(0, mutedMonitor.Level);
        var mutedWritten = Drain(mutedChannel.Reader);
        Assert.NotEmpty(mutedWritten);
        Assert.All(mutedWritten, chunk => Assert.All(chunk, b => Assert.Equal(0, b)));
        Assert.DoesNotContain(mutedWritten, chunk => chunk.SequenceEqual(buffer));

        // A live Others gate is independent of a muted mic gate.
        var micMute = new StreamMute();
        micMute.Toggle();
        var othersMute = new StreamMute();
        var liveMonitor = new AudioLevelMonitor();
        var liveChannel = Channel.CreateUnbounded<byte[]>();
        var liveSource = new MutedAudioSource(
            new ScriptedSource(w => w.TryWrite(buffer)), othersMute);

        await liveSource.CaptureAsync(
            new LevelTrackedWriter(liveChannel.Writer, liveMonitor),
            TestContext.Current.CancellationToken);

        Assert.True(liveMonitor.Level > 0.5);
        Assert.True(liveChannel.Reader.TryRead(out var received));
        Assert.Equal(buffer, received);
    }

    [Fact]
    public void DisposeForwardsToTheWrappedSource()
    {
        var inner = new ScriptedSource(_ => { });

        new MutedAudioSource(inner, new StreamMute()).Dispose();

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
