using System.Threading.Channels;
using Sancho.Console.Audio;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The mute gate for one stream: state, the byte-measured silence budget, the
/// fast-unmute discharge, and the independence of two gate instances. No model
/// or capture device is involved.
/// </summary>
public class StreamMuteTests
{
    /// <summary>A near-full-scale PCM16 chunk; used to prove it is not forwarded while muted.</summary>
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

    private static void AssertAllZero(IEnumerable<byte[]> chunks)
    {
        foreach (var chunk in chunks)
            Assert.All(chunk, b => Assert.Equal(0, b));
    }

    [Fact]
    public void StartsActive()
    {
        Assert.False(new StreamMute().IsMuted);
    }

    [Fact]
    public void ToggleFlipsMutedState()
    {
        var mute = new StreamMute();

        mute.Toggle();
        Assert.True(mute.IsMuted);

        mute.Toggle();
        Assert.False(mute.IsMuted);
    }

    [Fact]
    public void MutedSpeechNeverMovesTheMeter()
    {
        var mute = new StreamMute();
        mute.Toggle();
        var meter = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var writer = new LevelTrackedWriter(channel.Writer, meter);

        for (var i = 0; i < 10; i++)
            mute.Forward(Signal(4800), writer);

        // Only the injected silence reaches the publish boundary, so the
        // muted speech never moves the meter.
        Assert.Equal(0, meter.Level);
    }

    [Fact]
    public void FlushBudgetSumsExactlyAcrossIrregularChunkSizes()
    {
        var mute = new StreamMute();
        mute.Toggle();
        var channel = Channel.CreateUnbounded<byte[]>();
        // Odd and uneven sizes model Linux/macOS short reads: a chunk count
        // would under-fill the gap, the byte budget does not.
        var sizes = new[] { 137, 4096, 4800, 999, 6000, 2400, 1 };
        var total = 0;
        var index = 0;

        while (total < StreamMute.FlushBytes)
        {
            Assert.True(mute.Forward(Signal(sizes[index++ % sizes.Length]), channel.Writer));
            foreach (var chunk in Drain(channel.Reader))
            {
                Assert.All(chunk, b => Assert.Equal(0, b));
                total += chunk.Length;
            }
        }

        Assert.Equal(StreamMute.FlushBytes, total);

        // The next captured chunk arrives after the budget and is discarded.
        Assert.True(mute.Forward(Signal(4800), channel.Writer));
        Assert.Empty(Drain(channel.Reader));
    }

    [Fact]
    public void ShortReadsStillEmitTheFullGap()
    {
        var mute = new StreamMute();
        mute.Toggle();
        var channel = Channel.CreateUnbounded<byte[]>();

        // `FlushBytes / 480` reads of 480 bytes sum to exactly the budget.
        var reads = StreamMute.FlushBytes / 480;
        for (var i = 0; i < reads; i++)
            mute.Forward(Signal(480), channel.Writer);

        var written = Drain(channel.Reader);
        Assert.Equal(StreamMute.FlushBytes, written.Sum(c => c.Length));
        AssertAllZero(written);
    }

    [Fact]
    public void SustainedMuteForwardsNothingAfterTheGap()
    {
        var mute = new StreamMute();
        mute.Toggle();
        var channel = Channel.CreateUnbounded<byte[]>();
        var chunk = Signal(4800);

        // Five minutes of capture at 10 chunks/s.
        for (var i = 0; i < 5 * 60 * 10; i++)
            mute.Forward(chunk, channel.Writer);

        var written = Drain(channel.Reader);
        Assert.Equal(StreamMute.FlushBytes, written.Sum(c => c.Length));
        AssertAllZero(written);
    }

    [Fact]
    public void FastUnmuteDischargesTheGapThenForwardsTheLiveChunk()
    {
        var mute = new StreamMute();
        var meter = new AudioLevelMonitor();
        var channel = Channel.CreateUnbounded<byte[]>();
        var writer = new LevelTrackedWriter(channel.Writer, meter);

        // Live audio captured before the press is forwarded as-is.
        var preMute = Signal(4800);
        Assert.True(mute.Forward(preMute, writer));

        // Mute: one captured chunk becomes part of the silence budget.
        mute.Toggle();
        Assert.True(mute.Forward(Signal(4800), writer));

        // Unmute: the *rest* of the gap must be written before the live chunk.
        mute.Toggle();
        var postMute = Signal(4800);
        Assert.True(mute.Forward(postMute, writer));

        var written = Drain(channel.Reader);

        // Order: pre-mute live, then zeros summing to the full silence gap, then
        // the post-mute live chunk last. Discharge-after-forward would fail here.
        Assert.True(written.Count >= 3);
        Assert.Same(preMute, written[0]);
        Assert.Same(postMute, written[^1]);

        var middle = written[1..^1];
        Assert.All(middle, chunk => Assert.All(chunk, b => Assert.Equal(0, b)));
        Assert.Equal(StreamMute.FlushBytes, middle.Sum(c => c.Length));

        Assert.Equal(1, written.Count(c => ReferenceEquals(c, postMute)));
        Assert.True(meter.Level > 0.5, "the live post-unmute chunk must move the meter");
    }

    [Fact]
    public void TwoInstancesToggleIndependently()
    {
        var mic = new StreamMute();
        var others = new StreamMute();
        var micChannel = Channel.CreateUnbounded<byte[]>();
        var othersChannel = Channel.CreateUnbounded<byte[]>();

        mic.Toggle();
        var liveOthers = Signal(4800);
        Assert.True(mic.Forward(Signal(4800), micChannel.Writer));
        Assert.True(others.Forward(liveOthers, othersChannel.Writer));

        // Muting the mic leaves the Others gate live and its silence budget untouched.
        Assert.True(mic.IsMuted);
        Assert.False(others.IsMuted);
        Assert.True(othersChannel.Reader.TryRead(out var received));
        Assert.Same(liveOthers, received);
        Assert.All(Drain(micChannel.Reader), chunk => Assert.All(chunk, b => Assert.Equal(0, b)));

        others.Toggle();
        Assert.True(others.IsMuted);
        Assert.True(mic.IsMuted);
    }
}
