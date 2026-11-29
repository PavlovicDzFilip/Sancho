using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// End-to-end batching through the Orchestrator: a fake clock, a scripted
/// transcription stream and explicit <see cref="Orchestrator.SendDueUtterances"/>
/// (the same work the wake loop does) — never a real sleep. Pins the
/// acceptance criteria: one message per burst, never while speaking or
/// transcribing, per-stream meeting holds, typed-first, and no flush on mute or
/// a single interrupt.
/// </summary>
public class UtteranceBatchingFlowTests
{
    private static readonly ConsoleKeyInfo EnterKey =
        new('\r', ConsoleKey.Enter, shift: false, alt: false, control: false);
    private static readonly ConsoleKeyInfo MuteKey =
        new('\0', ConsoleKey.F2, shift: false, alt: false, control: false);
    private static readonly ConsoleKeyInfo CtrlC =
        new('\u0003', ConsoleKey.C, shift: false, alt: false, control: true);

    [Fact]
    public async Task TwoUtterancesInOneBurstBecomeOneAgentMessage()
    {
        var (orchestrator, display, agent, clock) = Create();

        await Drive(orchestrator,
            new TranscriptionEvent.Completed("first", FromMic: true),
            new TranscriptionEvent.Completed("second", FromMic: true));

        Assert.Empty(agent!.Sent);
        Assert.Equal(new[] { "first", "second" }, QueueTexts(display));

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();

        Assert.Equal(
            "first" + Environment.NewLine + "second",
            Assert.Single(agent.Sent));
        Assert.Empty(QueueTexts(display));
    }

    [Fact]
    public async Task NoMessageIsSentWhileSpeechOrDecodeIsInProgress()
    {
        var (orchestrator, _, agent, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("earlier", FromMic: true));
        orchestrator.InputQueue.MarkReady();

        clock.Now = 4_000;
        await Drive(orchestrator, new TranscriptionEvent.SpeechDetected(true));
        orchestrator.SendDueUtterances();
        Assert.Empty(agent!.Sent);

        clock.Now = 5_000;
        await Drive(orchestrator, new TranscriptionEvent.Decoding(true));
        orchestrator.SendDueUtterances();
        Assert.Empty(agent.Sent);

        clock.Now = 5_300;
        await Drive(orchestrator, new TranscriptionEvent.Completed("later", FromMic: true));
        orchestrator.SendDueUtterances();
        Assert.Empty(agent.Sent); // only 300 ms since the segment closed

        clock.Now = 9_000;
        orchestrator.SendDueUtterances();
        Assert.Equal(
            "earlier" + Environment.NewLine + "later",
            Assert.Single(agent.Sent));
    }

    [Fact]
    public async Task SpeechOnsetBeforeTheDeadlineBlocksTheSend()
    {
        var (orchestrator, _, agent, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("batch", FromMic: true));

        clock.Now = UtteranceHold.SilenceMilliseconds - 1;
        await Drive(orchestrator, new TranscriptionEvent.SpeechDetected(true));

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();

        Assert.Empty(agent!.Sent);
    }

    [Fact]
    public async Task PauseLongerThanTheSilenceSendsTheEarlierBatchFirst()
    {
        var (orchestrator, _, agent, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("first", FromMic: true));

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();
        Assert.Equal(new[] { "first" }, agent!.Sent);

        clock.Now = UtteranceHold.SilenceMilliseconds + 1;
        await Drive(orchestrator, new TranscriptionEvent.Completed("second", FromMic: true));
        clock.Now = UtteranceHold.SilenceMilliseconds * 2 + 1;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();

        Assert.Equal(new[] { "first", "second" }, agent.Sent);
    }

    [Fact]
    public async Task ShortDiscardedSpeechStillReleasesTheHeldBatch()
    {
        var (orchestrator, _, agent, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("kept", FromMic: true));

        clock.Now = 100;
        await Drive(orchestrator, new TranscriptionEvent.SpeechDetected(true));
        clock.Now = 200;
        await Drive(orchestrator, new TranscriptionEvent.CandidateDropped(true));

        clock.Now = 4_200;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();

        Assert.Equal("kept", Assert.Single(agent!.Sent));
    }

    [Fact]
    public async Task DroppedCandidateRestartsTheSilence()
    {
        var (orchestrator, _, agent, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("kept", FromMic: true));
        orchestrator.InputQueue.MarkReady();

        clock.Now = 3_000;
        await Drive(orchestrator, new TranscriptionEvent.SpeechDetected(true));
        clock.Now = 3_200;
        await Drive(orchestrator, new TranscriptionEvent.CandidateDropped(true));

        clock.Now = 7_199;
        orchestrator.SendDueUtterances();
        Assert.Empty(agent!.Sent);

        clock.Now = 7_200;
        orchestrator.SendDueUtterances();
        Assert.Equal("kept", Assert.Single(agent.Sent));
    }

    [Fact]
    public async Task ReadyAfterTheSilenceSendsImmediately()
    {
        var (orchestrator, _, agent, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("hi", FromMic: true));

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();

        Assert.Equal("hi", Assert.Single(agent!.Sent));
    }

    [Fact]
    public async Task ReadyBeforeTheSilenceSendsAfterTheRemainingGap()
    {
        var (orchestrator, _, agent, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("hi", FromMic: true));

        clock.Now = 1_000;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();
        Assert.Empty(agent!.Sent);

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.SendDueUtterances();
        Assert.Equal("hi", Assert.Single(agent.Sent));
    }

    [Fact]
    public async Task TypedEnterSendsImmediatelyAndIsNotMergedWithHeldSpeech()
    {
        var (orchestrator, _, agent, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("spoken", FromMic: true));
        orchestrator.InputQueue.MarkReady();

        Type(orchestrator, "typed");
        orchestrator.HandleKey(EnterKey);

        Assert.Equal(new[] { "typed" }, agent!.Sent);

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();
        Assert.Equal(new[] { "typed", "spoken" }, agent.Sent);
    }

    [Fact]
    public async Task TypedEnterWhileBusyDrainsAheadOfHeldSpokenBatch()
    {
        var (orchestrator, _, agent, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("spoken", FromMic: true));

        Type(orchestrator, "typed");
        orchestrator.HandleKey(EnterKey);

        // Only the typed commit is in the send queue; the spoken line is held.
        Assert.Equal(new[] { "typed" }, orchestrator.InputQueue.Snapshot().Select(line => line.Text));
        Assert.Empty(agent!.Sent);

        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();
        Assert.Equal(new[] { "typed" }, agent.Sent);

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();
        Assert.Equal(new[] { "typed", "spoken" }, agent.Sent);
    }

    [Fact]
    public async Task MuteDoesNotFlushTheHeldBatch()
    {
        var (orchestrator, _, agent, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("kept", FromMic: true));

        orchestrator.HandleKey(MuteKey);
        Assert.Empty(agent!.Sent);

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();
        Assert.Equal("kept", Assert.Single(agent.Sent));
    }

    [Fact]
    public async Task SingleInterruptKeepsTheHeldBatch()
    {
        var (orchestrator, display, agent, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("kept", FromMic: true));

        orchestrator.HandleKey(CtrlC);
        Assert.Empty(agent!.Sent);
        Assert.Contains("kept", QueueTexts(display));

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();
        Assert.Equal("kept", Assert.Single(agent.Sent));
    }

    [Fact]
    public async Task NotesModeAppendsEachUtteranceImmediately()
    {
        var path = Path.Combine(Path.GetTempPath(), "sancho-notes-" + Guid.NewGuid() + ".md");
        var (orchestrator, _, _, _) = Create(["--notes"], withAgent: false);
        var writer = new StreamWriter(path, append: false) { AutoFlush = true };
        try
        {
            typeof(Orchestrator)
                .GetField("_notes", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(orchestrator, writer);

            await Drive(orchestrator,
                new TranscriptionEvent.Completed("one", FromMic: true),
                new TranscriptionEvent.Completed("two", FromMic: true));
            await writer.DisposeAsync();

            var lines = await File.ReadAllLinesAsync(path, TestContext.Current.CancellationToken);
            Assert.Equal(new[] { "one", "two" }, lines);
        }
        finally
        {
            await writer.DisposeAsync();
            File.Delete(path);
        }
    }

    [Fact]
    public async Task MeetingStreamsBatchIndependentlyAndNeverMix()
    {
        var (orchestrator, _, agent, clock) = Create(["--meeting"]);
        await Drive(orchestrator,
            new TranscriptionEvent.Completed("me one", FromMic: true),
            new TranscriptionEvent.Completed("me two", FromMic: true));

        // Others is speaking continuously while the mic silence elapses.
        clock.Now = 100;
        await Drive(orchestrator, new TranscriptionEvent.SpeechDetected(FromMic: false));

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();
        Assert.Equal(
            "Me: me one" + Environment.NewLine + "Me: me two",
            Assert.Single(agent!.Sent));

        clock.Now = 5_000;
        await Drive(orchestrator, new TranscriptionEvent.Decoding(FromMic: false));
        clock.Now = 5_100;
        await Drive(orchestrator, new TranscriptionEvent.Completed("other one", FromMic: false));

        clock.Now = 9_100;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();

        Assert.Equal(new[]
        {
            "Me: me one" + Environment.NewLine + "Me: me two",
            "Others: other one",
        }, agent.Sent);
        Assert.DoesNotContain(agent.Sent,
            message => message.Contains("Me:", StringComparison.Ordinal)
                       && message.Contains("Others:", StringComparison.Ordinal));
    }

    [Fact]
    public async Task BatchIsEchoedToChatAsIndividualLinesOnce()
    {
        var (orchestrator, display, agent, clock) = Create();
        await Drive(orchestrator,
            new TranscriptionEvent.Completed("first", FromMic: true),
            new TranscriptionEvent.Completed("second", FromMic: true));

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();

        Assert.Single(agent!.Sent);
        var chat = ChatTexts(display);
        Assert.Equal(1, chat.Count(text => text == "💬 first"));
        Assert.Equal(1, chat.Count(text => text == "💬 second"));
    }

    [Fact]
    public async Task ReleasedBatchStaysAboveNewerHeldLines()
    {
        var (orchestrator, display, _, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("older", FromMic: true));

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.SendDueUtterances(); // agent busy: released into the queue
        Assert.Equal(new[] { "older" }, QueueTexts(display));

        clock.Now = UtteranceHold.SilenceMilliseconds + 1;
        await Drive(orchestrator, new TranscriptionEvent.Completed("newer", FromMic: true));

        Assert.Equal(new[] { "older", "newer" }, QueueTexts(display));
    }

    [Fact]
    public async Task PlainOutputPrintsOneLinePerUtterance()
    {
        var output = new StringWriter();
        var (orchestrator, _, _, _) = Create(interactive: false, output: output);
        await Drive(orchestrator,
            new TranscriptionEvent.Completed("a", FromMic: true),
            new TranscriptionEvent.Completed("b", FromMic: true));

        var text = output.ToString();
        Assert.Equal(1, Count(text, "💬 a"));
        Assert.Equal(1, Count(text, "💬 b"));
        Assert.Equal(2, Count(text, "💬"));
    }

    [Fact]
    public async Task FailedTranscriptionKeepsTheHeldBatchVisible()
    {
        var (orchestrator, display, agent, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("held", FromMic: true));

        await DriveFailure(orchestrator, "boom");

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.InputQueue.MarkReady();
        orchestrator.SendDueUtterances();

        Assert.Empty(agent!.Sent);
        Assert.Contains("held", QueueTexts(display));
        Assert.True(display.Input.IsAvailable);
    }

    [Fact]
    public async Task StoppedQueueRejectionKeepsTheHeldBatchVisible()
    {
        var (orchestrator, display, agent, clock) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("held", FromMic: true));
        orchestrator.InputQueue.Stop();

        clock.Now = UtteranceHold.SilenceMilliseconds;
        orchestrator.SendDueUtterances();

        Assert.Empty(agent!.Sent);
        Assert.Contains("held", QueueTexts(display));
        Assert.True(orchestrator.Hold.IsClosed);
    }

    [Fact]
    public async Task AgentStreamEndClosesTheHold()
    {
        var (orchestrator, display, agent, _) = Create();
        await Drive(orchestrator, new TranscriptionEvent.Completed("held", FromMic: true));

        using var lifetime = new CancellationTokenSource();
        await orchestrator.ConsumeAgentEventsAsync(agent!.RunAsync(lifetime.Token), lifetime);

        Assert.True(orchestrator.Hold.IsClosed);
        Assert.Contains("held", QueueTexts(display));
        Assert.False(display.Input.IsAvailable);
    }

    // ── Helpers ────────────────────────────────────────────────────

    private sealed class FakeClock
    {
        public long Now;
    }

    private static (
        Orchestrator Orchestrator,
        Display Display,
        StubAgent? Agent,
        FakeClock Clock) Create(
        string[]? args = null, bool interactive = true, bool withAgent = true,
        StringWriter? output = null)
    {
        var agent = withAgent ? new StubAgent { InterruptInFlight = true } : null;
        output ??= new StringWriter();
        var display = new Display(output, () => (120, 40), interactive);
        var clock = new FakeClock();
        var orchestrator = new Orchestrator(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse(args ?? []),
            agentService: agent,
            display: display,
            micMonitor: new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance);
        orchestrator.Clock = () => clock.Now;
        return (orchestrator, display, agent, clock);
    }

    private static void Type(Orchestrator orchestrator, string text)
    {
        foreach (var character in text)
            orchestrator.HandleKey(new ConsoleKeyInfo(character, ConsoleKey.NoName, false, false, false));
    }

    private static string[] QueueTexts(Display display) =>
        display.CurrentState.Queue.Select(cell => cell.Text).ToArray();

    private static string[] ChatTexts(Display display) =>
        display.CurrentState.Chat.Select(cell => cell.Text).ToArray();

    private static async Task Drive(Orchestrator orchestrator, params TranscriptionEvent[] events)
    {
        using var lifetime = new CancellationTokenSource();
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
