using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console.Audio;
using Sancho.Console.Config;
using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Model-backed mute tests: real silero VAD + whisper, with the capture feed
/// driven through <see cref="MicrophoneMute"/> so the gate — not a stub — is
/// what decides which audio reaches the decoder. Skipped when the fixture or
/// the small.en model is absent.
/// </summary>
[Trait("Category", "Slow")]
public class MutePipelineTests
{
    private const string ExpectedPhrase = "the quick brown fox jumps over the lazy dog";

    private readonly record struct GateStep(byte[] Audio, bool Muted);

    [Fact]
    public async Task MutedSpeechAfterThePressIsNeverTranscribed()
    {
        var fixture = await LoadFixtureOrSkipAsync();

        // Muted from the press: two seconds of silence, then everything is
        // discarded. The VAD never hears speech.
        var events = await RunGatedAsync([new GateStep(fixture, Muted: true)],
            TestContext.Current.CancellationToken);

        Assert.Empty(events.OfType<TranscriptionEvent.Completed>());
        Assert.DoesNotContain(events, e => e is TranscriptionEvent.SpeechDetected);
    }

    [Fact]
    public async Task InProgressUtteranceFinalisesOnMute()
    {
        var fixture = await LoadFixtureOrSkipAsync();

        // Speech is fed, then the press replaces the closing silence and the
        // rest of the fixture with the 2 s budget. The open utterance must be
        // delivered as its own line, not held until (or merged with) later.
        var events = await RunGatedAsync(
            [new GateStep(fixture, Muted: false), new GateStep(fixture, Muted: true)],
            TestContext.Current.CancellationToken);

        var completed = events.OfType<TranscriptionEvent.Completed>().ToList();
        var utterance = Assert.Single(completed);
        Assert.Contains(ExpectedPhrase, utterance.Transcript, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SpeechBeforeAndAfterMuteAreTwoSeparateLines()
    {
        var fixture = await LoadFixtureOrSkipAsync();

        // Before, during and after a mute. Only the before and after passes
        // may produce a line; a merged utterance would collapse them into one.
        var events = await RunGatedAsync(
            [
                new GateStep(fixture, Muted: false),
                new GateStep(fixture, Muted: true),
                new GateStep(fixture, Muted: false),
                new GateStep(SyntheticAudio.Zeros(24000, 2), Muted: false),
            ],
            TestContext.Current.CancellationToken);

        var completed = events.OfType<TranscriptionEvent.Completed>().ToList();
        Assert.Equal(2, completed.Count);
        Assert.All(completed, c =>
            Assert.Contains(ExpectedPhrase, c.Transcript, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task FastUnmuteKeepsPostUnmuteSpeech()
    {
        var fixture = await LoadFixtureOrSkipAsync();

        // A brief mute, then unmute before the budget is spent. The discharge
        // must precede — not replace — the live post-unmute speech.
        var events = await RunGatedAsync(
            [
                new GateStep(fixture, Muted: false),
                new GateStep(SyntheticAudio.Zeros(24000, 0.2), Muted: true),
                new GateStep(fixture, Muted: false),
                new GateStep(SyntheticAudio.Zeros(24000, 2), Muted: false),
            ],
            TestContext.Current.CancellationToken);

        var completed = events.OfType<TranscriptionEvent.Completed>().ToList();
        Assert.Equal(2, completed.Count);
        Assert.All(completed, c =>
            Assert.Contains(ExpectedPhrase, c.Transcript, StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task MeetingMuteGatesOnlyTheMicStream()
    {
        var fixture = await LoadFixtureOrSkipAsync();

        // The mic is muted; the same speech on the system-audio stream must
        // still be transcribed and tagged as Others.
        var events = await RunMeetingGatedAsync(fixture, fixture,
            TestContext.Current.CancellationToken);

        var completed = events.OfType<TranscriptionEvent.Completed>().ToList();
        Assert.NotEmpty(completed);
        Assert.All(completed, c => Assert.False(c.FromMic));
        Assert.All(completed, c =>
            Assert.Contains(ExpectedPhrase, c.Transcript, StringComparison.OrdinalIgnoreCase));
    }

    // ── Helpers ────────────────────────────────────────────────────

    private static LocalTranscriptionService CreateService() => new(
        NullLogger<LocalTranscriptionService>.Instance,
        new LocalSttModels(NullLogger<LocalSttModels>.Instance, WhisperModels.Small));

    private static bool SmallModelAvailable()
    {
        var spec = WhisperModels.Small;
        var directory = Path.Combine(SanchoPaths.ModelsDir, spec.ModelDirName);
        return File.Exists(Path.Combine(directory, spec.EncoderFile))
               && File.Exists(Path.Combine(directory, spec.DecoderFile))
               && File.Exists(Path.Combine(directory, spec.TokensFile))
               && File.Exists(Path.Combine(directory, LocalSttModels.SileroVadFileName));
    }

    private static string? FindFixture()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "fixtures");
        return Directory.Exists(directory)
            ? Directory.GetFiles(directory)
                .FirstOrDefault(f => new[] { ".wav", ".m4a", ".mp3", ".aac", ".flac" }
                    .Contains(Path.GetExtension(f).ToLowerInvariant()))
            : null;
    }

    private static async Task<byte[]> LoadFixtureOrSkipAsync()
    {
        if (!SmallModelAvailable())
            Assert.Skip("small.en not downloaded — run sancho once (downloads small.en).");

        var fixture = FindFixture();
        if (fixture is null)
            Assert.Skip("No audio fixture present — record the expected phrase into Sancho.Tests/fixtures/.");

        return await AudioFixture.LoadAs24kMonoPcm16Async(
            fixture, TestContext.Current.CancellationToken);
    }

    private static async Task<List<TranscriptionEvent>> RunGatedAsync(
        IReadOnlyList<GateStep> steps, CancellationToken ct)
    {
        var mute = new MicrophoneMute();
        var channel = Channel.CreateUnbounded<byte[]>();
        var muted = false;
        foreach (var step in steps)
        {
            if (step.Muted != muted)
            {
                mute.Toggle();
                muted = step.Muted;
            }

            await foreach (var chunk in AudioFixture.Chunked(step.Audio, ChunkSamples: 2400))
                mute.Forward(chunk, channel.Writer, null);
        }

        channel.Writer.TryComplete();

        var events = new List<TranscriptionEvent>();
        await foreach (var evt in CreateService().TranscribeAsync(
                           channel.Reader.ReadAllAsync(ct), ct))
            events.Add(evt);
        return events;
    }

    private static async Task<List<TranscriptionEvent>> RunMeetingGatedAsync(
        byte[] micAudio, byte[] loopbackAudio, CancellationToken ct)
    {
        var mute = new MicrophoneMute();
        mute.Toggle(); // muted from the press

        var mic = Channel.CreateUnbounded<byte[]>();
        await foreach (var chunk in AudioFixture.Chunked(micAudio, ChunkSamples: 2400))
            mute.Forward(chunk, mic.Writer, null);
        mic.Writer.TryComplete();

        var others = Channel.CreateUnbounded<byte[]>();
        await foreach (var chunk in AudioFixture.Chunked(loopbackAudio, ChunkSamples: 2400))
            others.Writer.TryWrite(chunk);
        others.Writer.TryComplete();

        var events = new List<TranscriptionEvent>();
        await foreach (var evt in CreateService().TranscribeMeetingAsync(
                           mic.Reader.ReadAllAsync(ct), others.Reader.ReadAllAsync(ct), ct))
            events.Add(evt);
        return events;
    }
}
