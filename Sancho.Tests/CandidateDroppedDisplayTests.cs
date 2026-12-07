using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// UI contract for a dropped candidate: the hint returns to the idle listening
/// prompt, and nothing is queued or appended. Driven
/// by a scripted event stream, never a microphone.
/// </summary>
public class CandidateDroppedDisplayTests
{
    private const string IdleHint = "🎤 Start talking…";

    [Fact]
    public async Task DroppedCandidate_ResetsHintToIdleListeningPrompt()
    {
        var display = new Display();
        var orchestrator = CreateOrchestrator(display, agentService: null);

        await DriveAsync(orchestrator,
            new TranscriptionEvent.Decoding(true),
            new TranscriptionEvent.CandidateDropped(true));

        Assert.Equal(IdleHint, display.Transcript.LastHint);
        Assert.Empty(orchestrator.InputQueue.Snapshot());
    }

    [Fact]
    public void TranscriptionEventCasesAreExactlyTheHandledSet()
        => ClosedUnionAssertions.AssertCases<TranscriptionEvent>(
            "CandidateDropped", "Completed", "Connected", "Decoding",
            "Delta", "Failed", "Reconnecting", "SpeechDetected");


    private static Orchestrator CreateOrchestrator(
        Display display, AgentService? agentService) => OrchestratorTestSeams.Create(
        audioSourceFactory: null!,
        transcriptionService: null!,
        cliArgs: CliArgs.Parse([]),
        agentService: agentService,
        display: display,
        micMonitor: new AudioLevelMonitor(),
        logger: NullLogger<Orchestrator>.Instance);

    private static async Task DriveAsync(Orchestrator orchestrator, params TranscriptionEvent[] events)
    {
        using var lifetime = new CancellationTokenSource();
        await orchestrator.ConsumeTranscriptionEvents(Scripted(events), lifetime, lifetime.Token);
    }

    private static async IAsyncEnumerable<TranscriptionEvent> Scripted(
        TranscriptionEvent[] events, [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var evt in events)
        {
            ct.ThrowIfCancellationRequested();
            yield return evt;
        }

        await Task.CompletedTask;
    }
}
