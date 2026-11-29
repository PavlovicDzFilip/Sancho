using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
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
/// Typed text behaves exactly like one completed spoken utterance: same queue,
/// batching, meeting label, notes file, plain line and stopped-assistant rule.
/// Every flow is built with no transcription service, so any accidental trip
/// through speech recognition would throw.
/// </summary>
public class TypedInputFlowTests
{
    private static readonly ConsoleKeyInfo EnterKey =
        new('\r', ConsoleKey.Enter, shift: false, alt: false, control: false);
    private static readonly ConsoleKeyInfo MuteKey =
        new('\0', ConsoleKey.F2, shift: false, alt: false, control: false);

    [Fact]
    public void TypedLineQueuesAndFlushesExactlyLikeSpeech()
    {
        var agent = new StubAgent();
        var (orchestrator, display, output, _) = Create([], agent);
        orchestrator.InputQueue.MarkReady();

        Type(orchestrator, "hi");
        orchestrator.HandleKey(EnterKey);

        Assert.Equal(new[] { "hi" }, agent.Sent);
        Assert.Empty(display.CurrentState.Queue);
        var chat = Assert.Single(display.CurrentState.Chat);
        Assert.Equal("💬 hi", chat.Text);
        Assert.Equal(1, Count(output.ToString(), "💬 hi"));
    }

    [Fact]
    public void TypedLineDuringABusyTurnSendsFirstAndIsNotMergedWithSpeech()
    {
        var agent = new StubAgent();
        var (orchestrator, display, _, _) = Create([], agent);
        var clock = 0L;
        orchestrator.Clock = () => clock;
        orchestrator.SubmitUtterance("spoken", fromMic: true); // held while busy

        Type(orchestrator, "typed");

        // While editing, the draft lives only in the input row: not in chat, not
        // in the queued area.
        Assert.DoesNotContain(display.CurrentState.Queue, cell => cell.Text.Contains("typed"));
        Assert.DoesNotContain(display.CurrentState.Chat, cell => cell.Text.Contains("typed"));
        Assert.Contains("❯ typed▌", string.Join('\n', display.ComposeCurrentFrame()));

        orchestrator.HandleKey(EnterKey);

        // Only the typed commit enters the queue; the spoken line is still held.
        Assert.Equal(new[] { "typed" }, orchestrator.InputQueue.Snapshot().Select(line => line.Text));
        Assert.Contains(display.CurrentState.Queue, cell => cell.Text == "typed" && cell.Ansi is null);
        Assert.Contains("⏳ typed", string.Join('\n', display.ComposeCurrentFrame()));
        Assert.DoesNotContain(display.CurrentState.Chat, cell => cell.Text.Contains("typed"));

        orchestrator.InputQueue.MarkReady();
        orchestrator.TryFlushBuffer();

        // Typed drains first and is never merged into the held spoken batch.
        Assert.Equal(new[] { "typed" }, agent.Sent);

        clock = UtteranceHold.SilenceMilliseconds;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();

        Assert.Equal(new[] { "typed", "spoken" }, agent.Sent);
        Assert.Contains(display.CurrentState.Chat, cell => cell.Text == "💬 typed");
    }

    [Fact]
    public async Task TypedLineIsLabelledMeInMeetingMode()
    {
        var agent = new StubAgent();
        var (orchestrator, display, _, _) = Create(["--meeting"], agent);
        var clock = 0L;
        orchestrator.Clock = () => clock;

        Type(orchestrator, "hi");
        orchestrator.HandleKey(EnterKey);

        Assert.Equal("Me: hi", Assert.Single(orchestrator.InputQueue.Snapshot()).Text);
        Assert.Contains(display.CurrentState.Queue,
            cell => cell.Text == "Me: hi" && cell.Ansi == Display.HistoryColor.Me.Ansi);

        orchestrator.InputQueue.MarkReady();
        orchestrator.TryFlushBuffer();
        Assert.Equal(new[] { "Me: hi" }, agent.Sent);
        Assert.Contains(display.CurrentState.Chat,
            cell => cell.Text == "💬 Me: hi" && cell.Ansi == Display.HistoryColor.Me.Ansi);

        // The other speaker's line still goes through the hold; typed input
        // bypassing it does not change the spoken path.
        using var lifetime = new CancellationTokenSource();
        await Drive(orchestrator, lifetime,
            new TranscriptionEvent.Completed("other", FromMic: false));
        Assert.Contains(display.CurrentState.Queue, cell => cell.Text == "Others: other");

        clock = UtteranceHold.SilenceMilliseconds;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();

        Assert.Contains("Others: other", agent.Sent);
        Assert.Contains(display.CurrentState.Chat,
            cell => cell.Text == "💬 Others: other" && cell.Ansi == Display.HistoryColor.Others.Ansi);
    }

    [Fact]
    public async Task NotesModeTypedLineIsOneFileLineAndNoChatLine()
    {
        var path = Path.Combine(Path.GetTempPath(), "sancho-notes-" + Guid.NewGuid() + ".md");
        var (orchestrator, display, _, _) = Create(["--notes"], agent: null);
        var writer = new StreamWriter(path, append: false) { AutoFlush = true };
        try
        {
            SetNotes(orchestrator, writer);

            Type(orchestrator, "note");
            orchestrator.HandleKey(EnterKey);
            await writer.DisposeAsync();

            var lines = await File.ReadAllLinesAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal(new[] { "note" }, lines);
            Assert.Empty(orchestrator.InputQueue.Snapshot());
            Assert.DoesNotContain(display.CurrentState.Chat, cell => cell.Text.Contains("note"));
            Assert.Equal("", display.Input.Draft);
        }
        finally
        {
            await writer.DisposeAsync();
            File.Delete(path);
        }
    }

    [Fact]
    public void NotesWriteFailureWarnsAndKeepsTheRunAlive()
    {
        var path = Path.Combine(Path.GetTempPath(), "sancho-notes-" + Guid.NewGuid() + ".md");
        var (orchestrator, display, _, logger) = Create(["--notes"], agent: null);
        var writer = new StreamWriter(path, append: false) { AutoFlush = true };
        writer.Dispose();
        SetNotes(orchestrator, writer);
        try
        {
            Type(orchestrator, "note");
            Assert.True(orchestrator.HandleKey(EnterKey));

            Assert.Contains(display.CurrentState.Chat,
                cell => cell.Text.Contains("Could not write notes"));
            Assert.Contains(logger.Entries,
                entry => entry.Level == LogLevel.Error && entry.Message.Contains("Could not write notes"));
            Assert.Equal("", display.Input.Draft);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void WhitespaceOnlyEnterSendsNothingAndClears()
    {
        var agent = new StubAgent();
        var (orchestrator, display, _, _) = Create([], agent);
        orchestrator.InputQueue.MarkReady();

        Type(orchestrator, "   ");
        orchestrator.HandleKey(EnterKey);

        Assert.Equal("", display.Input.Draft);
        Assert.Empty(orchestrator.InputQueue.Snapshot());
        Assert.Empty(agent.Sent);
        Assert.DoesNotContain(display.CurrentState.Chat, cell => cell.Text.Contains("💬"));
    }

    [Fact]
    public void UnavailableInputRefusesCommitAndKeepsTheDraft()
    {
        var agent = new StubAgent();
        var (orchestrator, display, _, _) = Create([], agent);
        display.Input.SetAvailable(false); // redirected stdin, queue still alive

        Type(orchestrator, "keep");
        orchestrator.HandleKey(EnterKey);

        Assert.Equal("keep", display.Input.Draft);
        Assert.Empty(orchestrator.InputQueue.Snapshot());
        Assert.Empty(agent.Sent);
    }

    [Fact]
    public void TypedLinePrintsOnceInPlainOutput()
    {
        var agent = new StubAgent();
        var (orchestrator, _, output, _) = Create([], agent, interactive: false);
        orchestrator.InputQueue.MarkReady();

        Type(orchestrator, "hi");
        orchestrator.HandleKey(EnterKey);

        var text = output.ToString();
        Assert.Equal(1, Count(text, "💬 hi"));
        Assert.DoesNotContain('\u001b', text);
        Assert.Equal(new[] { "hi" }, agent.Sent);
    }

    [Fact]
    public void TypedInputWorksWhileMuted()
    {
        var agent = new StubAgent();
        var (orchestrator, display, _, _) = Create([], agent);
        orchestrator.InputQueue.MarkReady();

        orchestrator.HandleKey(MuteKey);
        orchestrator.RenderStatus();
        Assert.Contains("🔇 muted", display.Transcript.LastMeters);

        Type(orchestrator, "hi");
        orchestrator.HandleKey(EnterKey);

        orchestrator.RenderStatus();
        Assert.Contains("🔇 muted", display.Transcript.LastMeters);
        Assert.Equal(new[] { "hi" }, agent.Sent);
    }

    [Fact]
    public async Task TypedInputStillReachesTheAgentAfterTranscriptionFails()
    {
        var agent = new StubAgent();
        var (orchestrator, _, _, _) = Create([], agent);
        orchestrator.InputQueue.MarkReady();

        await DriveFailure(orchestrator, "boom");

        Type(orchestrator, "hi");
        orchestrator.HandleKey(EnterKey);

        Assert.Equal(new[] { "hi" }, agent.Sent);
    }

    [Fact]
    public async Task StoppedAssistantKeepsTheDraftAndSendsNothing()
    {
        var agent = new StubAgent();
        var (orchestrator, display, _, _) = Create([], agent);

        using var lifetime = new CancellationTokenSource();
        await orchestrator.ConsumeAgentEventsAsync(EmptyEvents(), lifetime);

        Assert.False(display.Input.IsAvailable);

        Type(orchestrator, "keep");
        orchestrator.HandleKey(EnterKey);

        Assert.Equal("keep", display.Input.Draft);
        Assert.Empty(orchestrator.InputQueue.Snapshot());
        Assert.Empty(agent.Sent);
    }

    // ── Helpers ────────────────────────────────────────────────────

    private static void Type(Orchestrator orchestrator, string text)
    {
        foreach (var character in text)
            orchestrator.HandleKey(new ConsoleKeyInfo(character, ConsoleKey.NoName, false, false, false));
    }

    private static void SetNotes(Orchestrator orchestrator, StreamWriter writer) =>
        typeof(Orchestrator)
            .GetField("_notes", BindingFlags.Instance | BindingFlags.NonPublic)!
            .SetValue(orchestrator, writer);

    private static (
        Orchestrator Orchestrator,
        Display Display,
        StringWriter Output,
        ListLogger<Orchestrator> Logger) Create(
        string[] args, StubAgent? agent, bool interactive = true)
    {
        var writer = new StringWriter();
        var display = new Display(writer, () => (120, 40), interactive);
        var mic = new AudioLevelMonitor();
        var factory = new AudioSourceFactory(NullLoggerFactory.Instance, display);
        var logger = new ListLogger<Orchestrator>();
        var orchestrator = new Orchestrator(
            audioSourceFactory: factory,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse(args),
            agentService: agent,
            display: display,
            micMonitor: mic,
            logger: logger);
        return (orchestrator, display, writer, logger);
    }

    private static async Task Drive(Orchestrator orchestrator, CancellationTokenSource lifetime,
        params TranscriptionEvent[] events)
    {
        await orchestrator.ConsumeTranscriptionEvents(Scripted(events), lifetime, lifetime.Token);
    }

    private static async Task DriveFailure(Orchestrator orchestrator, string message)
    {
        // A separate capture token keeps the consumer alive after Failed cancels
        // capture, which is exactly the run that must keep accepting typed input.
        using var capture = new CancellationTokenSource();
        using var lifetime = new CancellationTokenSource();
        await orchestrator.ConsumeTranscriptionEvents(
            Scripted([new TranscriptionEvent.Failed(message)]), capture, lifetime.Token);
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

    private static async IAsyncEnumerable<AgentEvent> EmptyEvents()
    {
        await Task.CompletedTask;
        yield break;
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
}
