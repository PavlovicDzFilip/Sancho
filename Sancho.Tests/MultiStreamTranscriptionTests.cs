using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

public sealed class MultiStreamTranscriptionTests
{
    [Fact]
    public async Task AbortSkipsTheFinalDecode()
    {
        var buffer = new AgentStreamBuffer(capacity: 4);
        var acceptedChunks = 0;
        var finalDecodes = 0;
        buffer.Writer.TryWrite([1, 2]);

        var consume = LocalTranscriptionService.ConsumeStreamAsync(
            buffer.ReadAllAsync(TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken,
            _ => acceptedChunks++,
            () => finalDecodes++);
        await WaitUntilAsync(() => acceptedChunks == 1);

        buffer.Abort();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => consume);

        Assert.Equal(1, acceptedChunks);
        Assert.Equal(0, finalDecodes);
    }

    [Fact]
    public async Task TaggedTranscriptIsDeliveredOnlyToItsWorkspace()
    {
        using var display = new Display(
            [new AgentDescriptor("first", 1, "first"), new AgentDescriptor("second", 2, "second")],
            new StringWriter(), () => (100, 30), OutputMode.Plain, () => false, showRoster: true);
        var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
        var first = OrchestratorTestSeams.CreateWorkspace(
            CliArgs.Parse([]), new RecordingAgent(), display, new AudioLevelMonitor(), null,
            factory, id: "first", number: 1, displayName: "first");
        var second = OrchestratorTestSeams.CreateWorkspace(
            CliArgs.Parse([]), new RecordingAgent(), display, new AudioLevelMonitor(), null,
            factory, id: "second", number: 2, displayName: "second");
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [first, second], display, new AudioLevelMonitor());
        using var capture = new CancellationTokenSource();

        await orchestrator.ConsumeTranscriptionEvents(
            One(new TranscriptionEvent.Completed("hello", FromMic: true, AgentId: "second")),
            capture, CancellationToken.None);

        Assert.Empty(first.InputQueue.Snapshot());
        Assert.Collection(second.InputQueue.Snapshot(), item => Assert.Equal("hello", item.Text));
    }

    private static async IAsyncEnumerable<TranscriptionEvent> One(TranscriptionEvent evt)
    {
        yield return evt;
        await Task.CompletedTask;
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition())
            await Task.Delay(1, timeout.Token);
    }
}
