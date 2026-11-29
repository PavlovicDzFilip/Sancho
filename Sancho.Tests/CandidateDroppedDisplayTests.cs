using System.Reflection;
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
/// prompt, nothing is queued or appended, and notes mode writes no line. Driven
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
        var queue = (AgentInputQueue)typeof(Orchestrator)
            .GetField("_inputQueue", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(orchestrator)!;
        Assert.Empty(queue.Snapshot());
    }

    [Fact]
    public async Task NotesMode_DroppedCandidate_WritesNoNotesLine()
    {
        var path = Path.Combine(Path.GetTempPath(), "sancho-notes-" + Guid.NewGuid() + ".md");
        var display = new Display();
        var orchestrator = CreateOrchestrator(display, agentService: null);
        var writer = new StreamWriter(path, append: false) { AutoFlush = true };
        try
        {
            typeof(Orchestrator)
                .GetField("_notes", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(orchestrator, writer);

            await DriveAsync(orchestrator,
                new TranscriptionEvent.Completed("hello"),
                new TranscriptionEvent.Decoding(true),
                new TranscriptionEvent.CandidateDropped(true));

            writer.Flush();
            await writer.DisposeAsync(); // release the handle before reading
            var lines = File.ReadAllLines(path);

            Assert.Single(lines);
            Assert.Equal("hello", lines[0]);
            Assert.Equal(IdleHint, display.Transcript.LastHint);
        }
        finally
        {
            await writer.DisposeAsync();
            File.Delete(path);
        }
    }

    private static Orchestrator CreateOrchestrator(Display display, AgentService? agentService) => new(
        audioSourceFactory: null!,
        transcriptionService: null!,
        cliArgs: CliArgs.Parse([]),
        agentService: agentService,
        display: display,
        micMonitor: new AudioLevelMonitor(),
        logger: NullLogger<Orchestrator>.Instance);

    private static async Task DriveAsync(Orchestrator orchestrator, params TranscriptionEvent[] events)
    {
        var method = typeof(Orchestrator).GetMethod(
            "ConsumeTranscriptionEvents", BindingFlags.Instance | BindingFlags.NonPublic)!;
        using var lifetime = new CancellationTokenSource();
        await (Task)method.Invoke(orchestrator, [Scripted(events), lifetime, lifetime.Token])!;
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
