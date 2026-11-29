using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Meeting-mode speaker attribution: Me and Others each get one stable colour
/// on the same line format. Colour is applied only on the interactive path —
/// redirected output stays a plain labelled line.
/// </summary>
[Collection("Console capture")]
public class SpeakerStylingTests
{
    [Fact]
    public void MeAndOthersLinesUseDistinctStableColors()
    {
        Assert.NotEqual(Display.HistoryColor.Me.Ansi, Display.HistoryColor.Others.Ansi);
    }

    [Fact]
    public void QueuedLinesAreRenderedInTheirSpeakerColor()
    {
        var rows = Display.TranscriptPanel.ComposeContent(
            [
                new Display.TranscriptLine("Me: hi", Display.HistoryColor.Me),
                new Display.TranscriptLine("Others: yo", Display.HistoryColor.Others),
            ],
            currentDelta: null, hint: null, hintColor: null, width: 200);

        Assert.Contains(Display.FormatLine("  ⏳ Me: hi", Display.HistoryColor.Me), rows);
        Assert.Contains(Display.FormatLine("  ⏳ Others: yo", Display.HistoryColor.Others), rows);
    }

    [Fact]
    public void PlainLinesKeepTheDefaultFormat()
    {
        var rows = Display.TranscriptPanel.ComposeContent(
            [new Display.TranscriptLine("Me: hi")],
            currentDelta: null, hint: null, hintColor: null, width: 200);

        Assert.Contains("  ⏳ Me: hi", rows);
        Assert.DoesNotContain(rows, row => row.Contains('\e'));
    }

    [Fact]
    public void RedirectedQueuedLinesHaveNoAnsi()
    {
        Assert.True(Display.IsOutputRedirected, "the test host must redirect stdout");
        var display = new Display();
        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            display.Transcript.Set(
                [
                    new Display.TranscriptLine("Me: hi", Display.HistoryColor.Me),
                    new Display.TranscriptLine("Others: yo", Display.HistoryColor.Others),
                ],
                currentDelta: null);
        }
        finally
        {
            System.Console.SetOut(original);
        }

        var text = output.ToString();
        Assert.Contains("  ⏳ Me: hi", text);
        Assert.Contains("  ⏳ Others: yo", text);
        Assert.DoesNotContain("\e[", text);
    }

    [Fact]
    public void RedirectedHistoryKeepsSpeakerColoursOut()
    {
        Assert.True(Display.IsOutputRedirected, "the test host must redirect stdout");
        var agent = new CapturingAgent();
        var orchestrator = new Orchestrator(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse(["--meeting"]),
            agentService: agent,
            display: new Display(),
            micMonitor: new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance);

        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            orchestrator.InputQueue.EnqueueCommit(new QueuedSpeech("Others: hi", false, 1));
            orchestrator.InputQueue.MarkReady();
            orchestrator.TryFlushBuffer();
        }
        finally
        {
            System.Console.SetOut(original);
        }

        var text = output.ToString();
        Assert.DoesNotContain(Display.HistoryColor.Me.Ansi, text);
        Assert.DoesNotContain(Display.HistoryColor.Others.Ansi, text);
        Assert.Equal("Others: hi", Assert.Single(agent.Sent));
    }

    [Fact]
    public void SpeakerColorMapsMeAndOthers()
    {
        Assert.Same(Display.HistoryColor.Me, Orchestrator.SpeakerColor(true, meeting: true));
        Assert.Same(Display.HistoryColor.Others, Orchestrator.SpeakerColor(false, meeting: true));
        Assert.Null(Orchestrator.SpeakerColor(true, meeting: false));
        Assert.Null(Orchestrator.SpeakerColor(false, meeting: false));
    }

    private sealed class CapturingAgent : AgentService
    {
        public List<string> Sent { get; } = [];

        public override bool ContinueSession => false;
        public override bool Interrupt() => false;
        public override void Send(string sentence) => Sent.Add(sentence);
        public override void VerifyAvailable() { }
        public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) => [];
        public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages() => [];

        public override IAsyncEnumerable<AgentEvent> RunAsync(CancellationToken ct = default)
            => Empty();

        private static async IAsyncEnumerable<AgentEvent> Empty()
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
