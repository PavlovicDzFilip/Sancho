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
    public void RedirectedTranscriptUpdatesPrintNoQueuedOrLiveLines()
    {
        var display = new Display();
        Assert.True(display.IsPlain, "the test host must redirect stdout");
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
                currentDelta: "partial words");
        }
        finally
        {
            System.Console.SetOut(original);
        }

        // ⏳ and ▶ are interactive-only; the plain stream prints neither.
        Assert.Equal("", output.ToString());
    }

    [Fact]
    public void RedirectedHistoryKeepsSpeakerColoursOut()
    {
        var display = new Display();
        Assert.True(display.IsPlain, "the test host must redirect stdout");
        var agent = new CapturingAgent();
        var orchestrator = OrchestratorTestSeams.Create(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse([]),
            agentService: agent,
            display: display,
            micMonitor: new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance,
            subscribesToOthers: true);

        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            orchestrator.InputQueue.Add("Others: hi", fromMic: false);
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
    public async Task CompletedUtterancePrintsOnceAtCapture()
    {
        var display = new Display();
        var orchestrator = OrchestratorTestSeams.Create(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse([]),
            agentService: new CapturingAgent(),
            display: display,
            micMonitor: new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance);

        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            using var lifetime = new CancellationTokenSource();
            await orchestrator.ConsumeTranscriptionEvents(
                Scripted([new TranscriptionEvent.Completed("hello")],
                    TestContext.Current.CancellationToken), lifetime,
                TestContext.Current.CancellationToken);
        }
        finally
        {
            System.Console.SetOut(original);
        }

        var text = output.ToString();
        Assert.Equal(1, Count(text, "💬 hello"));
        Assert.DoesNotContain("\e[", text);
    }

    [Fact]
    public void SpeakerColorMapsMeAndOthers()
    {
        Assert.Same(Display.HistoryColor.Me, Orchestrator.SpeakerColor(true, meeting: true));
        Assert.Same(Display.HistoryColor.Others, Orchestrator.SpeakerColor(false, meeting: true));
        Assert.Null(Orchestrator.SpeakerColor(true, meeting: false));
        Assert.Null(Orchestrator.SpeakerColor(false, meeting: false));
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

    private static int Count(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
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
