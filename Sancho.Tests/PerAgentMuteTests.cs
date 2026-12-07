using System.Threading.Channels;
using Sancho.Console.Audio;
using Xunit;

namespace Sancho.Tests;

public sealed class PerAgentMuteTests
{
    [Fact]
    public async Task MutedCopyForwardsOnlySilence()
    {
        var mute = new StreamMute();
        var channel = Channel.CreateUnbounded<byte[]>();
        mute.Toggle();
        mute.Forward([1, 0, 2, 0], channel.Writer);
        channel.Writer.TryComplete();

        var sent = await channel.Reader.ReadAsync(TestContext.Current.CancellationToken);

        Assert.All(sent, sample => Assert.Equal(0, sample));
        Assert.False(channel.Reader.TryRead(out _));
    }

    [Fact]
    public async Task FastUnmuteDischargesSilenceBeforeForwardingSpeech()
    {
        var mute = new StreamMute();
        var channel = Channel.CreateUnbounded<byte[]>();
        mute.Toggle();
        mute.Toggle();
        mute.Forward([3, 0], channel.Writer);
        channel.Writer.TryComplete();

        Assert.All(await channel.Reader.ReadAsync(TestContext.Current.CancellationToken), sample => Assert.Equal(0, sample));
        Assert.Equal(new byte[] { 3, 0 }, await channel.Reader.ReadAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task OthersGateIsIndependentFromMicrophoneGate()
    {
        var micMute = new StreamMute();
        var othersMute = new StreamMute();
        var mic = Channel.CreateUnbounded<byte[]>();
        var others = Channel.CreateUnbounded<byte[]>();
        micMute.Toggle();
        micMute.Forward([1, 0], mic.Writer);
        othersMute.Forward([2, 0], others.Writer);
        mic.Writer.TryComplete();
        others.Writer.TryComplete();

        Assert.All(await mic.Reader.ReadAsync(TestContext.Current.CancellationToken), sample => Assert.Equal(0, sample));
        Assert.Equal(new byte[] { 2, 0 }, await others.Reader.ReadAsync(TestContext.Current.CancellationToken));
    }
}
