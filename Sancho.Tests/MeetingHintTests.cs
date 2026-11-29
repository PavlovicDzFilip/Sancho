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
/// The activity hint names the stream that is active. Speaking on the system
/// output never tells the user to start talking, and every stream returns to
/// the shared idle cue after its utterance. Single-stream wording is untouched.
/// </summary>
public class MeetingHintTests
{
    private const string MeetingIdle = "🎤 Me · 🔊 Others — listening…";

    [Fact]
    public async Task OthersSpeechNamesOthersAndNotTheUser()
    {
        var (orchestrator, display) = Create(["--meeting"]);

        await Drive(orchestrator, new TranscriptionEvent.SpeechDetected(false));

        Assert.Contains("Others", display.Transcript.LastHint);
        Assert.DoesNotContain("Start talking", display.Transcript.LastHint);
    }

    [Fact]
    public async Task MicrophoneSpeechNamesMe()
    {
        var (orchestrator, display) = Create(["--meeting"]);

        await Drive(orchestrator, new TranscriptionEvent.SpeechDetected(true));

        Assert.Contains("Me", display.Transcript.LastHint);
    }

    [Theory]
    [InlineData(true, "⏳ Transcribing Me…")]
    [InlineData(false, "⏳ Transcribing Others…")]
    public async Task DecodingNamesTheActiveStream(bool fromMic, string expected)
    {
        var (orchestrator, display) = Create(["--meeting"]);

        await Drive(orchestrator, new TranscriptionEvent.Decoding(fromMic));

        Assert.Equal(expected, display.Transcript.LastHint);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MeetingIdleHintReturnsAfterEitherUtterance(bool fromMic)
    {
        var (orchestrator, display) = Create(["--meeting"]);

        await Drive(orchestrator, new TranscriptionEvent.Completed("hello", fromMic));

        Assert.Equal(MeetingIdle, display.Transcript.LastHint);
    }

    [Fact]
    public async Task NonMeetingHintsAreUnchanged()
    {
        var (orchestrator, display) = Create([]);

        await Drive(orchestrator, new TranscriptionEvent.SpeechDetected(true));
        Assert.Equal("🎤 Listening — I'll transcribe when you pause", display.Transcript.LastHint);

        await Drive(orchestrator, new TranscriptionEvent.Decoding(true));
        Assert.Equal("⏳ Transcribing…", display.Transcript.LastHint);

        await Drive(orchestrator, new TranscriptionEvent.CandidateDropped(true));
        Assert.Equal("🎤 Start talking…", display.Transcript.LastHint);

        await Drive(orchestrator, new TranscriptionEvent.Connected());
        Assert.Equal("🎤 Start talking…", display.Transcript.LastHint);
    }

    private static (Orchestrator Orchestrator, Display Display) Create(string[] args)
    {
        var display = new Display();
        var orchestrator = new Orchestrator(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse(args),
            agentService: new SilentAgent(),
            display: display,
            micMonitor: new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance);
        return (orchestrator, display);
    }

    private static async Task Drive(Orchestrator orchestrator, params TranscriptionEvent[] events)
    {
        using var lifetime = new CancellationTokenSource();
        await orchestrator.ConsumeTranscriptionEvents(
            Scripted(events), lifetime, lifetime.Token);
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

    /// <summary>An agent that accepts speech but has no side effects or events.</summary>
    private sealed class SilentAgent : AgentService
    {
        public override bool ContinueSession => false;
        public override bool Interrupt() => false;
        public override void Send(string sentence) { }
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
