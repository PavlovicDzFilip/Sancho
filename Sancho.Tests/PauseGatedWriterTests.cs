using System.Threading.Channels;
using Sancho.Console;
using Sancho.Console.Audio;
using Xunit;

namespace Sancho.Tests;

public class PauseGatedWriterTests
{
    [Fact]
    public void RunningForwardsTheCapturedChunk()
    {
        var channel = Channel.CreateUnbounded<byte[]>();
        var writer = new PauseGatedWriter(channel.Writer, new InputPauseGate());
        var chunk = new byte[] { 1, 2, 3 };

        Assert.True(writer.TryWrite(chunk));
        Assert.True(channel.Reader.TryRead(out var received));
        Assert.Same(chunk, received);
    }

    [Fact]
    public void PausedDropsTheChunkAndWritesOneSharedHeartbeatPerWrite()
    {
        var channel = Channel.CreateUnbounded<byte[]>();
        var gate = new InputPauseGate();
        var writer = new PauseGatedWriter(channel.Writer, gate);
        gate.Toggle();

        var chunk = new byte[] { 9, 9, 9 };
        Assert.True(writer.TryWrite(chunk));
        Assert.True(writer.TryWrite(chunk));

        Assert.True(channel.Reader.TryRead(out var first));
        Assert.True(channel.Reader.TryRead(out var second));
        Assert.Empty(first);   // never the captured bytes
        Assert.Empty(second);
        Assert.Same(first, second); // one shared heartbeat instance
        Assert.False(channel.Reader.TryRead(out _));
    }

    [Fact]
    public async Task PausedWriteAsyncWritesTheHeartbeatNotTheChunk()
    {
        var channel = Channel.CreateUnbounded<byte[]>();
        var gate = new InputPauseGate();
        var writer = new PauseGatedWriter(channel.Writer, gate);
        gate.Toggle();

        await writer.WriteAsync(new byte[] { 7 }, TestContext.Current.CancellationToken);

        Assert.True(channel.Reader.TryRead(out var received));
        Assert.Empty(received);
    }

    [Fact]
    public void TryCompleteCompletesTheInnerChannel()
    {
        var channel = Channel.CreateUnbounded<byte[]>();
        var writer = new PauseGatedWriter(channel.Writer, new InputPauseGate());

        Assert.True(writer.TryComplete());
        Assert.False(writer.TryWrite(new byte[] { 1 }));
        Assert.True(channel.Reader.Completion.IsCompleted);
    }
}
