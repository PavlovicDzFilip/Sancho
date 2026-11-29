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
/// End-to-end rendering flows: plain output prints each finalized utterance
/// exactly once in every mode, emits no live delta or meter, and restores the
/// terminal once; the interactive path moves queued speech into chat.
/// </summary>
public class TwoPaneFlowTests
{
    private static readonly ConsoleKeyInfo TabKey =
        new('\t', ConsoleKey.Tab, shift: false, alt: false, control: false);
    private static readonly ConsoleKeyInfo MuteKey =
        new('\0', ConsoleKey.F2, shift: false, alt: false, control: false);
    private static readonly ConsoleKeyInfo CtrlC =
        new('\u0003', ConsoleKey.C, shift: false, alt: false, control: true);
    private static readonly ConsoleKeyInfo EnterKey =
        new('\r', ConsoleKey.Enter, shift: false, alt: false, control: false);
    private static readonly ConsoleKeyInfo EscapeKey =
        new('\u001b', ConsoleKey.Escape, shift: false, alt: false, control: false);

    private static ConsoleKeyInfo CharKey(char character) =>
        new(character, ConsoleKey.NoName, shift: false, alt: false, control: false);

    [Fact]
    public async Task HeldEventsSurviveAFlush()
    {
        var agent = new RecordingAgent();
        var (orchestrator, _, output, _) = Create([], agent, interactive: false);
        var clock = 0L;
        orchestrator.Clock = () => clock;

        await Drive(orchestrator,
            new TranscriptionEvent.Completed("A"),
            new TranscriptionEvent.Completed("B"));
        orchestrator.InputQueue.MarkReady();
        clock = 4_000;
        orchestrator.SendDueUtterances();
        await Drive(orchestrator, new TranscriptionEvent.Completed("C"));

        var text = output.ToString();
        Assert.Equal(1, Count(text, "💬 A"));
        Assert.Equal(1, Count(text, "💬 B"));
        Assert.Equal(1, Count(text, "💬 C"));
        Assert.Equal(3, Count(text, "💬"));
        Assert.Equal("A" + Environment.NewLine + "B", Assert.Single(agent.Sent));
    }

    [Fact]
    public async Task EachUtterancePrintsExactlyOnce()
    {
        var agent = new RecordingAgent();
        var (orchestrator, _, output, _) = Create(["--meeting"], agent, interactive: false);

        await Drive(orchestrator,
            new TranscriptionEvent.Completed("a", FromMic: true),
            new TranscriptionEvent.Completed("b", FromMic: false));

        var text = output.ToString();
        Assert.Equal(1, Count(text, "💬 Me: a"));
        Assert.Equal(1, Count(text, "💬 Others: b"));
        Assert.True(
            text.IndexOf("💬 Me: a", StringComparison.Ordinal) <
            text.IndexOf("💬 Others: b", StringComparison.Ordinal));
    }

    [Fact]
    public async Task NotesModePlainPrintsEachUtteranceOnce()
    {
        var path = Path.Combine(Path.GetTempPath(), "sancho-notes-" + Guid.NewGuid() + ".md");
        var (orchestrator, _, output, _) = Create(["--notes"], agent: null, interactive: false);
        var writer = new StreamWriter(path, append: false) { AutoFlush = true };
        try
        {
            typeof(Orchestrator)
                .GetField("_notes", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(orchestrator, writer);

            await Drive(orchestrator, new TranscriptionEvent.Completed("hello"));
            await writer.DisposeAsync();

            Assert.Equal(1, Count(output.ToString(), "💬 hello"));
            var lines = await File.ReadAllLinesAsync(path, TestContext.Current.CancellationToken);
            Assert.Single(lines);
            Assert.Equal("hello", lines[0]);
        }
        finally
        {
            await writer.DisposeAsync();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task LivePartialDeltasAreNotPrinted()
    {
        var (orchestrator, _, output, _) = Create([], new RecordingAgent(), interactive: false);

        await Drive(orchestrator,
            new TranscriptionEvent.Delta("par"),
            new TranscriptionEvent.Delta("tial"));

        var text = output.ToString();
        Assert.DoesNotContain("▶", text);
        Assert.DoesNotContain("partial", text);
    }

    [Fact]
    public async Task MeterIsNeverEmitted()
    {
        var (orchestrator, _, output, mic) = Create([], new RecordingAgent(), interactive: false);
        await Drive(orchestrator, new TranscriptionEvent.Connected());

        mic.Update(SignalChunk());
        orchestrator.RenderStatus();

        var text = output.ToString();
        Assert.DoesNotContain("mic:", text);
        Assert.DoesNotContain("▁", text);
    }

    [Fact]
    public async Task RepeatedStatusIsNotReemitted()
    {
        var (orchestrator, _, output, mic) = Create([], new RecordingAgent(), interactive: false);
        await Drive(orchestrator, new TranscriptionEvent.Connected());

        for (var i = 0; i < 5; i++)
        {
            mic.Update(SignalChunk());
            orchestrator.RenderStatus();
        }

        Assert.Equal(1, Count(output.ToString(), "transcription: connected"));
    }

    [Fact]
    public async Task RedirectedOutputContainsNoEscapeByte()
    {
        var (orchestrator, display, output, _) = Create([], new RecordingAgent(), interactive: false);
        display.History.AppendLine("🤖 assistant", Display.HistoryColor.Claude);

        await Drive(orchestrator,
            new TranscriptionEvent.Connected(),
            new TranscriptionEvent.SpeechDetected(true),
            new TranscriptionEvent.Completed("hello"),
            new TranscriptionEvent.Decoding(true),
            new TranscriptionEvent.CandidateDropped(true));
        orchestrator.RenderStatus();

        Assert.False(output.ToString().Contains('\u001b'), "redirected output must not contain ESC");
    }

    [Fact]
    public void QueuedMessagesMoveToTheMainPaneWhenTheTurnIsSent()
    {
        var agent = new RecordingAgent();
        var (orchestrator, display, output, _) = Create([], agent, interactive: true);

        orchestrator.InputQueue.EnqueueUtterances(
            [new QueuedSpeech("first", true, 1), new QueuedSpeech("second", true, 2)]);
        orchestrator.InputQueue.MarkReady();
        orchestrator.TryFlushBuffer();

        Assert.Empty(display.CurrentState.Queue);
        var text = output.ToString();
        Assert.Contains("💬 first", text);
        Assert.Contains("💬 second", text);
        Assert.Equal("first" + Environment.NewLine + "second", Assert.Single(agent.Sent));
    }

    [Fact]
    public void TabCyclesFocusWithoutTogglingMute()
    {
        var (orchestrator, display, _, _) = Create([], new RecordingAgent(), interactive: true);
        Assert.Equal(FocusPane.Input, display.CurrentFocus);

        orchestrator.RenderStatus();
        Assert.DoesNotContain("🔇 muted", display.Transcript.LastMeters);

        orchestrator.HandleKey(TabKey);

        Assert.Equal(FocusPane.Sidebar, display.CurrentFocus);
        orchestrator.RenderStatus();
        Assert.DoesNotContain("🔇 muted", display.Transcript.LastMeters);
    }

    [Fact]
    public void EveryLegendKeyIsHandled()
    {
        var actions = Enum.GetValues<LegendAction>().OrderBy(action => action).ToArray();
        var expected = new[]
        {
            LegendAction.Interrupt, LegendAction.Quit,
            LegendAction.Mute, LegendAction.SwitchFocus,
            LegendAction.SendDraft, LegendAction.DiscardDraft,
        }.OrderBy(action => action).ToArray();
        Assert.Equal(expected, actions);

        var interactive = WorkspaceFrame.ComposeLegend(notes: false, keysAvailable: true);
        Assert.Contains(interactive, e => e.Action == LegendAction.Interrupt);
        Assert.Contains(interactive, e => e.Action == LegendAction.Quit);
        Assert.Contains(interactive, e => e.Action == LegendAction.Mute);
        Assert.Contains(interactive, e => e.Action == LegendAction.SwitchFocus);
        Assert.Contains(interactive, e => e.Action == LegendAction.SendDraft);
        Assert.Contains(interactive, e => e.Action == LegendAction.DiscardDraft);

        var notes = WorkspaceFrame.ComposeLegend(notes: true, keysAvailable: true);
        Assert.DoesNotContain(notes, e => e.Action == LegendAction.Interrupt);
        Assert.Contains(notes, e => e.Action == LegendAction.Quit);
        Assert.Contains(notes, e => e.Action == LegendAction.SendDraft);
        Assert.Contains(notes, e => e.Action == LegendAction.DiscardDraft);

        var redirected = WorkspaceFrame.ComposeLegend(notes: false, keysAvailable: false);
        Assert.Equal(new[] { LegendAction.Quit }, redirected.Select(e => e.Action).ToArray());

        foreach (var entry in interactive)
            ExerciseLegendAction(entry.Action);
    }

    [Fact]
    public void TypedInputLegendIsListedInEveryInteractiveMode()
    {
        foreach (var notes in new[] { false, true })
        {
            var legend = WorkspaceFrame.ComposeLegend(notes: notes, keysAvailable: true);
            Assert.Contains(legend, entry => entry.Action == LegendAction.SendDraft);
            Assert.Contains(legend, entry => entry.Action == LegendAction.DiscardDraft);
        }

        var redirected = WorkspaceFrame.ComposeLegend(notes: false, keysAvailable: false);
        Assert.DoesNotContain(redirected, entry => entry.Action == LegendAction.SendDraft);
        Assert.DoesNotContain(redirected, entry => entry.Action == LegendAction.DiscardDraft);
    }

    [Fact]
    public void CompleteRestoresAndAnnouncesDoneOnce()
    {
        var writer = new StringWriter();
        var display = new Display(writer, () => (120, 40), interactive: true);

        display.Start(WorkspaceFrame.ComposeLegend(notes: false, keysAvailable: true));
        display.Complete();
        display.Complete();
        display.Stop();
        display.Dispose();

        var text = writer.ToString();
        Assert.Equal(1, Count(text, "\e[?25h"));   // cursor shown
        Assert.Equal(1, Count(text, "\e[?1049l")); // alternate buffer left
        Assert.Equal(1, Count(text, "✅ Done."));

        var cursor = text.IndexOf("\e[?25h", StringComparison.Ordinal);
        var leave = text.IndexOf("\e[?1049l", StringComparison.Ordinal);
        var done = text.IndexOf("✅ Done.", StringComparison.Ordinal);
        Assert.True(cursor >= 0 && leave > cursor && done > leave,
            "cursor restore, buffer leave and Done must run in order");
    }

    [Fact]
    public async Task RedirectedStdinKeyLoopWaitsAndQuits()
    {
        var (orchestrator, _, _, _) = Create([], new RecordingAgent(), interactive: false);
        orchestrator.ReadKey = () => throw new InvalidOperationException("stdin is redirected");

        using var cts = new CancellationTokenSource();
        var loop = orchestrator.RunKeyLoopAsync(cts, () => { });

        Assert.False(loop.IsCompleted);
        cts.Cancel();
        await loop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(loop.IsCompletedSuccessfully);
    }

    [Fact]
    public void BannerDoesNotRepeatLegendControls()
    {
        foreach (var (notes, meeting) in new[]
                 {
                     (false, false), (true, false), (false, true), (true, true),
                 })
        {
            var banner = string.Join('\n', Orchestrator.BuildStartupBanner(notes, meeting));
            Assert.DoesNotContain("Ctrl+C", banner);
            Assert.DoesNotContain("F2", banner);
            Assert.DoesNotContain("Tab", banner);
        }
    }

    // ── Helpers ────────────────────────────────────────────────────

    private static void ExerciseLegendAction(LegendAction action)
    {
        var (orchestrator, display, _, _) = Create([], new RecordingAgent(), interactive: true);
        var clock = 0L;
        orchestrator.Clock = () => clock;

        switch (action)
        {
            case LegendAction.SwitchFocus:
                Assert.Equal(FocusPane.Input, display.CurrentFocus);
                Assert.True(orchestrator.HandleKey(TabKey));
                Assert.Equal(FocusPane.Sidebar, display.CurrentFocus);
                break;
            case LegendAction.Mute:
                orchestrator.RenderStatus();
                Assert.DoesNotContain("🔇 muted", display.Transcript.LastMeters);
                Assert.True(orchestrator.HandleKey(MuteKey));
                Assert.Contains("🔇 muted", display.Transcript.LastMeters);
                break;
            case LegendAction.SendDraft:
                Assert.True(orchestrator.HandleKey(CharKey('h')));
                Assert.True(orchestrator.HandleKey(CharKey('i')));
                Assert.True(orchestrator.HandleKey(EnterKey));
                Assert.Equal(new[] { "hi" },
                    orchestrator.InputQueue.Snapshot().Select(line => line.Text));
                Assert.Equal("", display.Input.Draft);
                break;
            case LegendAction.DiscardDraft:
                Assert.True(orchestrator.HandleKey(CharKey('h')));
                Assert.True(orchestrator.HandleKey(CharKey('i')));
                Assert.True(orchestrator.HandleKey(EscapeKey));
                Assert.Equal("", display.Input.Draft);
                Assert.Empty(orchestrator.InputQueue.Snapshot());
                break;
            case LegendAction.Interrupt:
            case LegendAction.Quit:
                Assert.True(orchestrator.HandleKey(CtrlC));
                clock = 100;
                Assert.False(orchestrator.HandleKey(CtrlC));
                break;
            default:
                Assert.Fail($"Unhandled legend action: {action}");
                break;
        }
    }

    private static (Orchestrator Orchestrator, Display Display, StringWriter Output,
        AudioLevelMonitor Mic) Create(
        string[] args, AgentService? agent, bool interactive)
    {
        var writer = new StringWriter();
        var display = new Display(writer, () => (120, 40), interactive);
        var mic = new AudioLevelMonitor();
        var factory = new AudioSourceFactory(NullLoggerFactory.Instance, display);
        var orchestrator = new Orchestrator(
            audioSourceFactory: factory,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse(args),
            agentService: agent,
            display: display,
            micMonitor: mic,
            logger: NullLogger<Orchestrator>.Instance);
        return (orchestrator, display, writer, mic);
    }

    private static async Task Drive(Orchestrator orchestrator, params TranscriptionEvent[] events)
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

    private static byte[] SignalChunk()
    {
        var chunk = new byte[2400 * 2];
        for (var i = 0; i < 2400; i++)
        {
            chunk[i * 2] = 0xFF;
            chunk[i * 2 + 1] = 0x7F;
        }

        return chunk;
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

    private sealed class RecordingAgent : AgentService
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
