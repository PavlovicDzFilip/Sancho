using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console.Config;
using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Model-backed gate tests: the real silero VAD + whisper pipeline feeds
/// <see cref="LocalTranscriptionService"/>, and the tests assert that non-speech
/// audio yields no Completed transcript while normalized-but-quiet speech
/// still transcribes. Model and fixture must be on disk; the tests skip (never
/// download) when they are genuinely absent.
/// </summary>
public class HallucinationGuardDecodeTests
{
    private const string ExpectedPhrase = "the quick brown fox jumps over the lazy dog";
    private const int PipelineChunkBytes = 4800; // 2400 samples = 100 ms at 24 kHz

    [Fact]
    [Trait("Category", "Slow")]
    public async Task SustainedRoomTone_WritesNoTranscript()
    {
        var model = SelectModel();
        if (model is null)
            Assert.Skip("No whisper model downloaded — run sancho once.");

        var roomTone = await RoomTonePcmAsync(TestContext.Current.CancellationToken);
        var seconds = roomTone.Length / 2.0 / 24000;
        var loops = Math.Max(1, (int)Math.Ceiling(300.0 / seconds));
        var events = await RunLoopedAsync(model, roomTone, loops, TestContext.Current.CancellationToken);

        Assert.Equal(0, events.Completed);
        Assert.True(events.Decoding >= 1, "the room tone must trip the VAD (non-vacuous)");
        Assert.Equal(events.Decoding, events.Dropped);

        var seam = LocalTranscriptionService.DecideCandidate(
            "Thank you.", LocalTranscriptionService.ResampleTo16k(SyntheticAudio.ToFloats(roomTone)));
        Assert.NotNull(seam.AudioRejection);
    }

    [Fact]
    public async Task ZeroPcm30s_WritesNoTranscript()
    {
        var model = SelectModel();
        if (model is null)
            Assert.Skip("No whisper model downloaded — run sancho once.");

        var zeros = SyntheticAudio.Zeros(24000, 30);
        var events = await RunAsync(model, zeros, TestContext.Current.CancellationToken);

        Assert.Equal(0, events.Completed);
        var seam = LocalTranscriptionService.DecideCandidate(
            "Thank you.", LocalTranscriptionService.ResampleTo16k(SyntheticAudio.ToFloats(zeros)));
        Assert.NotNull(seam.AudioRejection);
    }

    [Fact]
    public async Task WhiteNoiseMinus50Dbfs30s_WritesNoTranscript()
    {
        var model = SelectModel();
        if (model is null)
            Assert.Skip("No whisper model downloaded — run sancho once.");

        var noise = SyntheticAudio.WhiteNoise(24000, 30, -50, 3);
        var events = await RunAsync(model, noise, TestContext.Current.CancellationToken);

        Assert.Equal(0, events.Completed);
        Assert.True(events.Decoding == 0 || events.Dropped == events.Decoding);

        var seam = LocalTranscriptionService.DecideCandidate(
            "Thank you.", LocalTranscriptionService.ResampleTo16k(SyntheticAudio.ToFloats(noise)));
        Assert.Equal(SpeechEvidenceRejection.StationaryNoise, seam.AudioRejection);
    }

    [Fact]
    public async Task ReportedHallucinationRecordings_WritesNoTranscript()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "fixtures", "hallucinations");
        var recordings = Directory.Exists(directory)
            ? Directory.GetFiles(directory)
                .Where(f => new[] { ".wav", ".m4a", ".mp3", ".aac", ".flac" }
                    .Contains(Path.GetExtension(f).ToLowerInvariant()))
                .ToArray()
            : [];
        if (recordings.Length == 0)
            Assert.Skip("No reported-hallucination recordings yet — add audio files to fixtures/hallucinations/.");

        var model = SelectModel();
        if (model is null)
            Assert.Skip("No whisper model downloaded — run sancho once.");

        foreach (var recording in recordings)
        {
            var pcm = await AudioFixture.LoadAs24kMonoPcm16Async(recording, TestContext.Current.CancellationToken);
            var events = await RunAsync(model, pcm, TestContext.Current.CancellationToken);
            Assert.Equal(0, events.Completed);
            Assert.True(events.Decoding >= 1, $"{recording} did not trip the VAD");
            Assert.Equal(events.Decoding, events.Dropped);
            var seam = LocalTranscriptionService.DecideCandidate(
                "Thank you.", LocalTranscriptionService.ResampleTo16k(SyntheticAudio.ToFloats(pcm)));
            Assert.NotNull(seam.AudioRejection);
        }
    }

    [Fact]
    public async Task NormalizedAttenuatedSpeech_StillTranscribesPhrase()
    {
        var fixture = FindFixture();
        if (fixture is null)
            Assert.Skip("No audio fixture present — record the expected phrase into Sancho.Tests/fixtures/.");
        if (!ModelAvailable(WhisperModels.Small))
            Assert.Skip("small.en not downloaded — run sancho once (downloads small.en).");

        var pcm = await AudioFixture.LoadAs24kMonoPcm16Async(fixture, TestContext.Current.CancellationToken);
        var floats = SyntheticAudio.ToFloats(pcm);
        var normalized = AudioFixture.NormalizeToRms(floats, -20.0);
        var attenuated = SyntheticAudio.Attenuate(normalized, 20.0);
        var events = await RunAsync(WhisperModels.Small, SyntheticAudio.ToPcm16(attenuated),
            TestContext.Current.CancellationToken);

        // Fail (not skip) when the model + fixture are present and nothing arrives.
        Assert.True(events.Completed >= 1, "normalized-then-attenuated speech produced no transcript");
        Assert.Contains(ExpectedPhrase, string.Join(" ", events.Texts), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task MeetingMode_SilentMicPlusNormalizedAttenuatedSystem_EmitsOnlyOthers()
    {
        var fixture = FindFixture();
        if (fixture is null)
            Assert.Skip("No audio fixture present — record the expected phrase into Sancho.Tests/fixtures/.");
        if (!ModelAvailable(WhisperModels.Small))
            Assert.Skip("small.en not downloaded — run sancho once (downloads small.en).");

        var pcm = await AudioFixture.LoadAs24kMonoPcm16Async(fixture, TestContext.Current.CancellationToken);
        var floats = SyntheticAudio.ToFloats(pcm);
        var normalized = AudioFixture.NormalizeToRms(floats, -20.0);
        var attenuated = SyntheticAudio.ToPcm16(SyntheticAudio.Attenuate(normalized, 20.0));
        var micSilence = SyntheticAudio.Zeros(24000, 3);

        var service = CreateService(WhisperModels.Small);
        var others = new List<string>();
        var meCompleted = 0;
        var completed = 0;
        await foreach (var evt in service.TranscribeMeetingAsync(
            AudioFixture.Chunked(micSilence, 2400),
            AudioFixture.Chunked(attenuated, 2400),
            TestContext.Current.CancellationToken))
        {
            if (evt is not TranscriptionEvent.Completed completedEvent)
                continue;
            completed++;
            if (completedEvent.SpokenBy == Speaker.Me)
                meCompleted++;
            else
                others.Add(completedEvent.Transcript);
        }

        Assert.Equal(0, meCompleted);
        Assert.True(completed >= 1, "expected at least one Others transcript");
        Assert.Contains(ExpectedPhrase, string.Join(" ", others), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ShutdownFlush_TrailingNoiseAfterSpeech_WritesNoExtraTranscript()
    {
        var fixture = FindFixture();
        if (fixture is null)
            Assert.Skip("No audio fixture present — record the expected phrase into Sancho.Tests/fixtures/.");
        if (!ModelAvailable(WhisperModels.Small))
            Assert.Skip("small.en not downloaded — run sancho once (downloads small.en).");

        var pcm = await AudioFixture.LoadAs24kMonoPcm16Async(fixture, TestContext.Current.CancellationToken);
        var normalized = AudioFixture.NormalizeToRms(SyntheticAudio.ToFloats(pcm), -20.0);
        // Speech, then silence to close the segment, then VAD-tripping non-speech
        // that reaches the shutdown flush.
        var audio = SyntheticAudio.ToPcm16(normalized)
            .Concat(SyntheticAudio.Zeros(24000, 2))
            .Concat(await RoomTonePcmAsync(TestContext.Current.CancellationToken))
            .ToArray();

        var events = await RunDetailedAsync(WhisperModels.Small, audio, TestContext.Current.CancellationToken);

        var lastPhrase = events.Events.FindLastIndex(
            e => e is TranscriptionEvent.Completed c &&
                 c.Transcript.Contains(ExpectedPhrase, StringComparison.OrdinalIgnoreCase));
        Assert.True(lastPhrase >= 0, "the speech phrase was not transcribed");

        var nextDecoding = events.Events.FindIndex(lastPhrase + 1, e => e is TranscriptionEvent.Decoding);
        Assert.True(nextDecoding >= 0, "the trailing noise did not reach a decode");
        var nextTerminal = events.Events.FindIndex(
            nextDecoding + 1,
            e => e is TranscriptionEvent.Completed or TranscriptionEvent.CandidateDropped);
        Assert.True(nextTerminal >= 0);
        Assert.IsType<TranscriptionEvent.CandidateDropped>(events.Events[nextTerminal]);
    }

    [Fact]
    public async Task EachDownloadedModelSize_RejectsRoomTone()
    {
        var roomTone = await RoomTonePcmAsync(TestContext.Current.CancellationToken);
        var tested = 0;
        foreach (var size in WhisperModels.SupportedSizes)
        {
            var spec = WhisperModels.TryGet(size)!;
            if (!ModelAvailable(spec))
                continue;
            tested++;

            var events = await RunAsync(spec, roomTone, TestContext.Current.CancellationToken);
            Assert.Equal(0, events.Completed);
            Assert.True(events.Decoding >= 1, $"{size}: room tone did not trip the VAD");
            Assert.Equal(events.Decoding, events.Dropped);
        }

        if (tested == 0)
            Assert.Skip("No whisper model downloaded — run sancho once.");
    }

    // ── Helpers ────────────────────────────────────────────────────

    private static LocalTranscriptionService CreateService(WhisperModelSpec spec) => new(
        NullLogger<LocalTranscriptionService>.Instance,
        new LocalSttModels(NullLogger<LocalSttModels>.Instance, spec));

    private static bool ModelAvailable(WhisperModelSpec spec)
    {
        var directory = Path.Combine(SanchoPaths.ModelsDir, spec.ModelDirName);
        return File.Exists(Path.Combine(directory, spec.EncoderFile))
               && File.Exists(Path.Combine(directory, spec.DecoderFile))
               && File.Exists(Path.Combine(directory, spec.TokensFile))
               && File.Exists(Path.Combine(directory, LocalSttModels.SileroVadFileName));
    }

    private static WhisperModelSpec? SelectModel()
    {
        if (ModelAvailable(WhisperModels.Small))
            return WhisperModels.Small;
        foreach (var size in WhisperModels.SupportedSizes)
        {
            var spec = WhisperModels.TryGet(size)!;
            if (ModelAvailable(spec))
                return spec;
        }

        return null;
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

    /// <summary>
    /// A real `fixtures/room-tone.*` recording takes precedence; otherwise a
    /// synthetic steady AC/motor hum stands in. It is non-speech but trips the
    /// VAD, which is what makes the criteria non-vacuous.
    /// </summary>
    private static async Task<byte[]> RoomTonePcmAsync(CancellationToken ct)
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "fixtures");
        var recording = Directory.Exists(directory)
            ? Directory.GetFiles(directory, "room-tone.*")
                .FirstOrDefault(f => new[] { ".wav", ".m4a", ".mp3", ".aac", ".flac" }
                    .Contains(Path.GetExtension(f).ToLowerInvariant()))
            : null;
        return recording is not null
            ? await AudioFixture.LoadAs24kMonoPcm16Async(recording, ct)
            : SyntheticAudio.Hum(24000, 10, 220, 8, -22, amHz: 3, amDepthDb: 15);
    }

    private sealed record EventSummary(int Decoding, int Completed, int Dropped, List<string> Texts)
    {
        public List<TranscriptionEvent> Events { get; } = [];
    }

    private static async Task<EventSummary> RunAsync(
        WhisperModelSpec spec, byte[] pcm, CancellationToken ct)
        => await RunDetailedAsync(spec, pcm, ct);

    private static async Task<EventSummary> RunDetailedAsync(
        WhisperModelSpec spec, byte[] pcm, CancellationToken ct)
    {
        var service = CreateService(spec);
        var summary = new EventSummary(0, 0, 0, []);
        await foreach (var evt in service.TranscribeAsync(AudioFixture.Chunked(pcm, 2400), ct))
        {
            switch (evt)
            {
                case TranscriptionEvent.Decoding:
                    summary = summary with { Decoding = summary.Decoding + 1 };
                    break;
                case TranscriptionEvent.Completed completed:
                    summary = summary with
                    {
                        Completed = summary.Completed + 1,
                        Texts = [.. summary.Texts, completed.Transcript],
                    };
                    break;
                case TranscriptionEvent.CandidateDropped:
                    summary = summary with { Dropped = summary.Dropped + 1 };
                    break;
            }

            summary.Events.Add(evt);
        }

        return summary;
    }

    private static async Task<EventSummary> RunLoopedAsync(
        WhisperModelSpec spec, byte[] pcm, int loops, CancellationToken ct)
    {
        var service = CreateService(spec);
        var summary = new EventSummary(0, 0, 0, []);
        await foreach (var evt in service.TranscribeAsync(Repeat(pcm, loops), ct))
        {
            switch (evt)
            {
                case TranscriptionEvent.Decoding:
                    summary = summary with { Decoding = summary.Decoding + 1 };
                    break;
                case TranscriptionEvent.Completed completed:
                    summary = summary with
                    {
                        Completed = summary.Completed + 1,
                        Texts = [.. summary.Texts, completed.Transcript],
                    };
                    break;
                case TranscriptionEvent.CandidateDropped:
                    summary = summary with { Dropped = summary.Dropped + 1 };
                    break;
            }

            summary.Events.Add(evt);
        }

        return summary;
    }

    private static async IAsyncEnumerable<byte[]> Repeat(
        byte[] pcm, int loops, [EnumeratorCancellation] CancellationToken ct = default)
    {
        for (var loop = 0; loop < loops; loop++)
        {
            for (var i = 0; i < pcm.Length; i += PipelineChunkBytes)
            {
                ct.ThrowIfCancellationRequested();
                yield return pcm.AsSpan(i, Math.Min(PipelineChunkBytes, pcm.Length - i)).ToArray();
            }
        }

        await Task.CompletedTask;
    }
}
