using System.Threading.Channels;
using Sancho.Console.Audio;
using Xunit;

namespace Sancho.Tests;

public class PauseAudioSourceTests
{
    [Fact]
    public async Task PassesChunksThroughWhileRunning()
    {
        var chunk = new byte[] { 1, 2, 3, 4 };

        var captured = await CaptureAsync(new ScriptedSource(chunk), () => false);

        Assert.Single(captured);
        Assert.Same(chunk, captured[0]);
    }

    [Fact]
    public async Task ReplacesPausedChunkWithSilenceOfTheSameLength()
    {
        var chunk = new byte[] { 1, 2, 3, 4 };

        var captured = await CaptureAsync(new ScriptedSource(chunk), () => true);

        Assert.Single(captured);
        Assert.Equal(chunk.Length, captured[0].Length);
        Assert.All(captured[0], b => Assert.Equal(0, b));
    }

    [Fact]
    public async Task PauseTakesEffectOnTheNextChunk()
    {
        var paused = false;
        var source = new ScriptedSource(
            new byte[] { 1, 1 },
            new byte[] { 2, 2 },
            new byte[] { 3, 3 });
        source.Wrote = index =>
        {
            if (index == 0)
                paused = true;
        };

        var captured = await CaptureAsync(source, () => paused);

        Assert.Equal(3, captured.Count);
        Assert.Equal(new byte[] { 1, 1 }, captured[0]);
        Assert.Equal(new byte[] { 0, 0 }, captured[1]);
        Assert.Equal(new byte[] { 0, 0 }, captured[2]);
    }

    [Fact]
    public async Task CompletesTheDownstreamWriterWithTheSource()
    {
        var channel = Channel.CreateUnbounded<byte[]>();

        await new PauseAudioSource(new ScriptedSource(new byte[] { 1 }), () => false)
            .CaptureAsync(channel.Writer, TestContext.Current.CancellationToken);

        // Draining also observes the completion signalled by the source.
        var drained = new List<byte[]>();
        await foreach (var chunk in channel.Reader.ReadAllAsync(TestContext.Current.CancellationToken))
            drained.Add(chunk);

        Assert.Single(drained);
        Assert.True(channel.Reader.Completion.IsCompleted);
    }

    private static async Task<List<byte[]>> CaptureAsync(IAudioSource source, Func<bool> isPaused)
    {
        var channel = Channel.CreateUnbounded<byte[]>();
        await new PauseAudioSource(source, isPaused)
            .CaptureAsync(channel.Writer, TestContext.Current.CancellationToken);

        var captured = new List<byte[]>();
        await foreach (var chunk in channel.Reader.ReadAllAsync(TestContext.Current.CancellationToken))
            captured.Add(chunk);
        return captured;
    }

    private sealed class ScriptedSource(params byte[][] chunks) : IAudioSource
    {
        public Action<int>? Wrote { get; set; }

        public async Task CaptureAsync(
            ChannelWriter<byte[]> writer, CancellationToken cancellationToken = default)
        {
            for (var i = 0; i < chunks.Length; i++)
            {
                await writer.WriteAsync(chunks[i], cancellationToken);
                Wrote?.Invoke(i);
            }

            writer.TryComplete();
        }
    }
}
