using Sancho.Console.Orchestration;
using Sancho.Console.Transcription;
using Sancho.Console;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Xunit;

namespace Sancho.Tests;

public sealed class SpeechHoldTests
{
    [Fact]
    public void QuietDeadlineIsIndependentAndUsesFourSeconds()
    {
        var hold = new SpeechHold();
        hold.Add("me", true, 1000);
        hold.Add("others", false, 2000);
        hold.Decoding(true, 1000);
        hold.Decoding(false, 2000);

        Assert.False(hold.IsDue(true, 3000)); // decode has not reached a terminal event
        hold.Completed(true, 3000);
        hold.Completed(false, 3000);
        Assert.False(hold.IsDue(true, 4999));
        Assert.True(hold.IsDue(true, 5000));
        Assert.False(hold.IsDue(false, 5999));
        Assert.True(hold.IsDue(false, 6000));
        Assert.Equal(new[] { "me", "others" }, hold.Snapshot().Select(line => line.Text));
        Assert.Equal(new[] { "me" }, hold.For(true).Select(line => line.Text));
    }

    [Fact]
    public void ResumedAndDroppedSpeechClearOpenStateAndRestartDeadline()
    {
        var hold = new SpeechHold();
        hold.Decoding(true, 1000);
        hold.SpeechDetected(true);
        Assert.False(hold.IsDue(true, 9000));
        hold.CandidateDropped(true, 6000);
        Assert.True(hold.IsDue(true, 10000));
    }

    [Fact]
    public void StreamMetricsTrackQueuedAudioAndActiveDecode()
    {
        var metrics = new TranscriptionStreamMetrics();
        metrics.ChunkQueued();
        metrics.DecodeActive();
        Assert.Equal(1, metrics.QueuedChunks);
        Assert.Equal(1, metrics.ActiveDecodes);
        metrics.ChunkConsumed();
        metrics.DecodeInactive();
        Assert.Equal(0, metrics.QueuedChunks);
        Assert.Equal(0, metrics.ActiveDecodes);
    }

    [Fact]
    public void ReadyCannotSendResumedSpeechUntilTheLatestDecodeCompletes()
    {
        var (workspace, agent, capture, setNow) = CreateWorkspace();
        using (capture)
        {
            workspace.InputQueue.MarkReady();
            workspace.ApplyTranscriptionEvent(new TranscriptionEvent.SpeechDetected(true), capture);
            workspace.ApplyTranscriptionEvent(new TranscriptionEvent.Decoding(true), capture);
            setNow(1000);
            workspace.ApplyTranscriptionEvent(new TranscriptionEvent.Completed("first", true), capture);
            Assert.Empty(agent.Sent);

            setNow(6000);
            workspace.ApplyTranscriptionEvent(new TranscriptionEvent.SpeechDetected(true), capture);
            workspace.TickSpeechHold();
            workspace.ApplyTranscriptionEvent(new TranscriptionEvent.Decoding(true), capture);
            workspace.TickSpeechHold();
            Assert.Empty(agent.Sent);

            setNow(10000);
            workspace.ApplyTranscriptionEvent(new TranscriptionEvent.Completed("second", true), capture);
            Assert.Equal(new[] { "first" + Environment.NewLine + "second" }, agent.Sent);
        }
    }

    [Fact]
    public void EmptyDecodeReleasesThePreviousUtteranceAfterSilence()
    {
        var (workspace, agent, capture, setNow) = CreateWorkspace();
        using (capture)
        {
            workspace.InputQueue.MarkReady();
            workspace.ApplyTranscriptionEvent(new TranscriptionEvent.Completed("first", true), capture);
            setNow(1000);
            workspace.ApplyTranscriptionEvent(new TranscriptionEvent.Decoding(true), capture);
            workspace.ApplyTranscriptionEvent(new TranscriptionEvent.Completed("", true), capture);
            setNow(5000);
            workspace.TickSpeechHold();
            Assert.Equal(new[] { "first" }, agent.Sent);
        }
    }

    [Fact]
    public void DueSpeechWaitsForQueuedCaptureAndActiveDecodeToClear()
    {
        var (workspace, agent, capture, setNow) = CreateWorkspace();
        using (capture)
        {
            var metrics = new TranscriptionStreamMetrics();
            workspace.SetStreamMetrics(true, metrics);
            workspace.InputQueue.MarkReady();
            workspace.ApplyTranscriptionEvent(new TranscriptionEvent.Decoding(true), capture);
            workspace.ApplyTranscriptionEvent(new TranscriptionEvent.Completed("held", true), capture);
            setNow(5000);
            metrics.ChunkQueued();
            workspace.TickSpeechHold();
            Assert.Empty(agent.Sent);
            metrics.ChunkConsumed();
            metrics.DecodeActive();
            workspace.TickSpeechHold();
            Assert.Empty(agent.Sent);
            metrics.DecodeInactive();
            workspace.TickSpeechHold();
            Assert.Equal(new[] { "held" }, agent.Sent);
        }
    }

    private static (AgentWorkspace Workspace, RecordingAgent Agent, CancellationTokenSource Capture, Action<long> SetNow)
        CreateWorkspace()
    {
        var clock = new long[1];
        var cli = CliArgs.Parse([]);
        var display = new Display(new StringWriter(), () => (80, 24), OutputMode.Interactive, () => true);
        var agent = new RecordingAgent();
        var orchestrator = OrchestratorTestSeams.Create(null!, null!, cli, agent, display, new AudioLevelMonitor());
        display.Start(WorkspaceHelp.Compose(cli, keyboardAvailable: true));
        orchestrator.Workspace.SpeechClock = () => clock[0];
        return (orchestrator.Workspace, agent, new CancellationTokenSource(), value => clock[0] = value);
    }
}
