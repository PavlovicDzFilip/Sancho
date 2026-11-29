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
/// <remarks>
/// The audio is trimmed to start and end on speech, so the injected silence
/// burst is the only thing separating the pre-mute utterance from the
/// post-unmute one. A zero-burst control proves the burst is what keeps them
/// apart: without it the same steps produce one merged transcript.
/// </remarks>
[Trait("Category", "Slow")]
public class MutePipelineTests
{
    private const string ExpectedPhrase = "the quick brown fox jumps over the lazy dog";
    // Trimming the edge silence can drop the leading article, so the trimmed
    // clips are checked against a stable fragment instead.
    private const string TrimmedPhraseFragment = "quick brown fox";

    private readonly record struct GateStep(byte[] Audio, bool Muted);

    [Fact]
    public async Task MutedSpeechAfterThePressIsNeverTranscribed()
    {
        var fixture = await LoadFixtureOrSkipAsync();

        // Muted from the press: the silence burst, then everything is
        // discarded. The VAD never hears speech.
        var events = await RunGatedAsync([new GateStep(fixture, Muted: true)],
            TestContext.Current.CancellationToken);

        Assert.Empty(events.OfType<TranscriptionEvent.Completed>());
        Assert.DoesNotContain(events, e => e is TranscriptionEvent.SpeechDetected);
    }

    [Fact]
    public async Task InProgressUtteranceFinalisesOnMute()
    {
        var speech = TrimSilence(await LoadFixtureOrSkipAsync());
        Assert.NotEmpty(speech);

        // Speech starts and ends at the audio edges. The press injects the only
        // closing silence; the post-unmute utterance must stay separate. A
        // zero-burst gate merges the two into one line (see the control test).
        var events = await RunGatedAsync(
            [
                new GateStep(speech, Muted: false),
                new GateStep(speech, Muted: true),
                new GateStep(speech, Muted: false),
            ],
            TestContext.Current.CancellationToken);

        var completed = events.OfType<TranscriptionEvent.Completed>().ToList();
        Assert.True(completed.Count == 2,
            $"got {completed.Count} line(s): [{string.Join(" | ", completed.Select(c => c.Transcript))}]");
        Assert.Contains(TrimmedPhraseFragment,
            string.Join(" ", completed.Select(c => c.Transcript)),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task SpeechBeforeAndAfterMuteAreTwoSeparateLines()
    {
        var speech = TrimSilence(await LoadFixtureOrSkipAsync());

        // Before, during and after a mute, with no fixture silence at the edges.
        // Only the injected burst separates the utterances; two lines prove it,
        // one merged line means the burst failed to close the open utterance.
        var events = await RunGatedAsync(
            [
                new GateStep(speech, Muted: false),
                new GateStep(speech, Muted: true),
                new GateStep(speech, Muted: false),
                new GateStep(SyntheticAudio.Zeros(24000, 2), Muted: false),
            ],
            TestContext.Current.CancellationToken);

        var completed = events.OfType<TranscriptionEvent.Completed>().ToList();
        Assert.True(completed.Count == 2,
            $"got {completed.Count} line(s): [{string.Join(" | ", completed.Select(c => c.Transcript))}]");
        Assert.All(completed, c => Assert.False(string.IsNullOrWhiteSpace(c.Transcript)));
        Assert.Contains(TrimmedPhraseFragment,
            string.Join(" ", completed.Select(c => c.Transcript)),
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task WithoutTheBurstBeforeAndAfterSpeechMerge()
    {
        var speech = TrimSilence(await LoadFixtureOrSkipAsync());

        // Control: a gate that discards muted audio but emits no closing
        // silence. With the fixture's edge silence trimmed away the two clips
        // run together, so exactly one merged utterance must come out.
        var events = await RunWithoutBurstAsync(
            [
                new GateStep(speech, Muted: false),
                new GateStep(speech, Muted: true),
                new GateStep(speech, Muted: false),
                new GateStep(SyntheticAudio.Zeros(24000, 2), Muted: false),
            ],
            TestContext.Current.CancellationToken);

        var completed = events.OfType<TranscriptionEvent.Completed>().ToList();
        Assert.Single(completed);
        Assert.Contains(TrimmedPhraseFragment, completed[0].Transcript, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task FastUnmuteKeepsPostUnmuteSpeech()
    {
        var speech = TrimSilence(await LoadFixtureOrSkipAsync());

        // A brief mute, then unmute before the budget is spent. The discharge
        // must precede — not replace — the live post-unmute speech, and must be
        // what closes the pre-mute utterance (the clips have no edge silence).
        var events = await RunGatedAsync(
            [
                new GateStep(speech, Muted: false),
                new GateStep(SyntheticAudio.Zeros(24000, 0.2), Muted: true),
                new GateStep(speech, Muted: false),
                new GateStep(SyntheticAudio.Zeros(24000, 2), Muted: false),
            ],
            TestContext.Current.CancellationToken);

        var completed = events.OfType<TranscriptionEvent.Completed>().ToList();
        Assert.True(completed.Count == 2,
            $"got {completed.Count} line(s): [{string.Join(" | ", completed.Select(c => c.Transcript))}]");
        Assert.Contains(TrimmedPhraseFragment,
            string.Join(" ", completed.Select(c => c.Transcript)),
            StringComparison.OrdinalIgnoreCase);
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

    /// <summary>
    /// Trims leading/trailing near-silence so the clip begins and ends on
    /// speech. The fixture peaks around 808 (−32 dBFS); 100 sits well below
    /// speech and above the digital-silence-only edges.
    /// </summary>
    private static byte[] TrimSilence(byte[] pcm, short threshold = 100)
    {
        var samples = pcm.Length / 2;
        var first = 0;
        var last = samples - 1;
        while (first <= last && Math.Abs((int)BitConverter.ToInt16(pcm, first * 2)) < threshold)
            first++;
        while (last >= first && Math.Abs((int)BitConverter.ToInt16(pcm, last * 2)) < threshold)
            last--;

        return first > last ? [] : pcm.AsSpan(first * 2, (last - first + 1) * 2).ToArray();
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
        return await TranscribeAsync(channel.Reader, ct);
    }

    /// <summary>Zero-burst control: muted steps are discarded with no silence emitted.</summary>
    private static async Task<List<TranscriptionEvent>> RunWithoutBurstAsync(
        IReadOnlyList<GateStep> steps, CancellationToken ct)
    {
        var channel = Channel.CreateUnbounded<byte[]>();
        foreach (var step in steps)
        {
            if (step.Muted)
                continue;

            await foreach (var chunk in AudioFixture.Chunked(step.Audio, ChunkSamples: 2400))
                channel.Writer.TryWrite(chunk);
        }

        channel.Writer.TryComplete();
        return await TranscribeAsync(channel.Reader, ct);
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

    private static async Task<List<TranscriptionEvent>> TranscribeAsync(
        ChannelReader<byte[]> reader, CancellationToken ct)
    {
        var events = new List<TranscriptionEvent>();
        await foreach (var evt in CreateService().TranscribeAsync(reader.ReadAllAsync(ct), ct))
            events.Add(evt);
        return events;
    }
}
