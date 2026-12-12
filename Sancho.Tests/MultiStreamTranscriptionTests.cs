using System.Collections.Concurrent;
using System.Threading.Channels;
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
    public async Task DynamicStreamRegistrationAcceptsLateAgentsAndWaitsForStreamsOnShutdown()
    {
        var registrations = Channel.CreateUnbounded<(
            string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)>();
        var started = new ConcurrentDictionary<string, TaskCompletionSource>();
        var releaseStreams = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var consumer = LocalTranscriptionService.RunRegisteredStreamsAsync(
            registrations.Reader.ReadAllAsync(TestContext.Current.CancellationToken),
            stream =>
            {
                started.GetOrAdd(stream.AgentId, _ =>
                    new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();
                return releaseStreams.Task;
            },
            TestContext.Current.CancellationToken);

        await registrations.Writer.WriteAsync(("first", true, EmptyAudio()), TestContext.Current.CancellationToken);
        await started.GetOrAdd("first", _ => new TaskCompletionSource()).Task
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await registrations.Writer.WriteAsync(("second", true, EmptyAudio()), TestContext.Current.CancellationToken);
        await started.GetOrAdd("second", _ => new TaskCompletionSource()).Task
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        registrations.Writer.TryComplete();

        Assert.False(consumer.IsCompleted);
        releaseStreams.TrySetResult();
        await consumer;
        Assert.Equal(2, started.Count);
    }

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

        first.InputQueue.MarkReady();
        second.InputQueue.MarkReady();
        first.SpeechClock = second.SpeechClock = () => Environment.TickCount64 + 5000;
        first.TickSpeechHold();
        second.TickSpeechHold();
        Assert.Empty(((RecordingAgent)first.Agent!).Sent);
        Assert.Equal(new[] { "hello" }, ((RecordingAgent)second.Agent!).Sent);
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

    private static async IAsyncEnumerable<byte[]> EmptyAudio()
    {
        await Task.CompletedTask;
        yield break;
    }
}
