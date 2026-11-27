using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console.Config;
using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// End-to-end decode tests: a recorded fixture is fed through the real
/// silero VAD + whisper pipeline and the transcript is asserted. Whisper's
/// greedy decode is deterministic for identical audio and the pinned model,
/// so the expected phrase can be matched tightly (case-insensitive).
/// </summary>
public class DecodeTests
{
    /// <summary>The sentence the fixture must contain — record it with a little silence around it.</summary>
    private const string ExpectedPhrase = "the quick brown fox jumps over the lazy dog";

    private static readonly string[] AudioExtensions = [".wav", ".m4a", ".mp3", ".aac", ".flac"];

    [Fact]
    public async Task FixtureSentence_TranscribesKnownPhrase()
    {
        var fixturesDir = Path.Combine(AppContext.BaseDirectory, "fixtures");
        var fixture = Directory.Exists(fixturesDir)
            ? Directory.GetFiles(fixturesDir)
                .FirstOrDefault(f => AudioExtensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
            : null;
        if (fixture is null)
            Assert.Skip("No audio fixture present — record the expected phrase into Sancho.Tests/fixtures/.");

        // Pinned to small.en: the expected phrase below is only valid for
        // that model's greedy decode, regardless of the user's --model choice.
        var modelDir = Path.Combine(SanchoPaths.ModelsDir, WhisperModels.Small.ModelDirName);
        if (!Directory.Exists(modelDir))
            Assert.Skip("Whisper model not downloaded yet — run sancho once (downloads small.en).");

        var pcm = await AudioFixture.LoadAs24kMonoPcm16Async(fixture, TestContext.Current.CancellationToken);
        var service = new LocalTranscriptionService(
            NullLogger<LocalTranscriptionService>.Instance,
            new LocalSttModels(NullLogger<LocalSttModels>.Instance, WhisperModels.Small));

        var completed = new List<string>();
        await foreach (var evt in service.TranscribeAsync(
            AudioFixture.Chunked(pcm, ChunkSamples: 2400), TestContext.Current.CancellationToken))
        {
            if (evt is TranscriptionEvent.Completed c)
                completed.Add(c.Transcript);
        }

        Assert.NotEmpty(completed);
        var transcript = string.Join(" ", completed);
        Assert.Contains(ExpectedPhrase, transcript, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void NormalizeToRms_ReachesMinus20DbfsWithoutClipping()
    {
        // A sine has a 3 dB crest factor, so -20 dBFS RMS sits well below full scale.
        var sine = SyntheticAudio.ToFloats(SyntheticAudio.PureTone(16000, 1.0, 440, -40));

        var normalized = AudioFixture.NormalizeToRms(sine);

        double sum = 0;
        var peak = 0.0;
        foreach (var sample in normalized)
        {
            sum += sample * (double)sample;
            peak = Math.Max(peak, Math.Abs(sample));
        }

        var rmsDbfs = 20 * Math.Log10(Math.Sqrt(sum / normalized.Length));
        Assert.InRange(rmsDbfs, -20.5, -19.5);
        Assert.True(peak <= 1.0, $"peak {peak} exceeds full scale");
    }

    [Fact]
    public void NormalizeToRms_AllZero_ReturnsUnchanged()
    {
        var zeros = new float[100];

        var normalized = AudioFixture.NormalizeToRms(zeros);

        Assert.All(normalized, sample => Assert.Equal(0f, sample));
    }

    [Fact]
    public void SyntheticAudio_RespectsRequestedSampleRate()
    {
        Assert.Equal(16000 * 2, SyntheticAudio.Zeros(16000, 1.0).Length);
        Assert.Equal(24000 * 2, SyntheticAudio.Zeros(24000, 1.0).Length);
        Assert.Equal(24000, SyntheticAudio.WhiteNoise(24000, 1.0, -50, 1).Length / 2);
    }
}
