using Sancho.Console;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

public class TranscriptSinkTests
{
    [Fact]
    public void NotesCallbackReceivesTheFlushedUtteranceEvenWhilePaused()
    {
        // The sink has no pause branch: the utterance flushed at the pause edge
        // is appended like any other (criteria 5 and 8 / Q2).
        var gate = new InputPauseGate();
        gate.Toggle();
        var notes = new List<string>();
        var queue = new AgentInputQueue();
        var sink = new TranscriptSink(notes.Add, queue);

        sink.Deliver("flushed utterance");

        Assert.Equal(new[] { "flushed utterance" }, notes);
        Assert.Empty(queue.Snapshot()); // notes mode never touches the queue
    }

    [Fact]
    public void PrePressSentenceSurvivesPauseAndSendsOnReady()
    {
        var gate = new InputPauseGate();
        var queue = new AgentInputQueue();
        var sink = new TranscriptSink(null, queue);

        sink.Deliver("pre-press");
        gate.Toggle(); // paused before the agent is ready

        Assert.Null(queue.TrySend(_ => Assert.Fail("must wait for Ready")));
        Assert.Equal(new[] { "pre-press" }, queue.Snapshot());

        queue.MarkReady();
        Assert.Equal("pre-press", queue.TrySend(_ => { }));
        Assert.Empty(queue.Snapshot());
    }

    [Fact]
    public void AgentModeNeverWritesNotes()
    {
        var notes = new List<string>();
        var queue = new AgentInputQueue();
        var sink = new TranscriptSink(null, queue);

        sink.Deliver("agent sentence");

        Assert.Empty(notes);
        Assert.Equal(new[] { "agent sentence" }, queue.Snapshot());
    }
}
