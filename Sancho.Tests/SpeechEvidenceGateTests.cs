using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Behaviour-pinned tests for the post-decode speech-evidence gate. Counter-examples
/// use 15 dB AM at 2 Hz so the level/run/modulation stages pass and the final
/// NoSpectralChange proves the fixture reached the spectral stage.
/// </summary>
public class SpeechEvidenceGateTests
{
    private const int Rate = 16000;
    private const double AmHz = 2.0;
    private const double AmDepthDb = 15;

    [Fact]
    public void DigitalSilence_IsRejectedAsSilent()
    {
        var evidence = SpeechEvidenceGate.Evaluate(new float[Rate * 2]);

        Assert.Equal(SpeechEvidenceRejection.Silent, evidence.Rejection);
    }

    [Fact]
    public void WhiteNoiseAtMinus50Dbfs_IsRejectedAsStationaryNoise()
    {
        var evidence = SpeechEvidenceGate.Evaluate(
            SyntheticAudio.ToFloats(SyntheticAudio.WhiteNoise(Rate, 3, -50, 3)));

        Assert.Equal(SpeechEvidenceRejection.StationaryNoise, evidence.Rejection);
    }

    [Fact]
    public void SteadyHarmonicTone_IsRejectedAsStationaryNoise()
    {
        // Truly steady (no AM): global p95 - p10 stays under the contrast floor.
        var evidence = SpeechEvidenceGate.Evaluate(
            SyntheticAudio.ToFloats(SyntheticAudio.Hum(Rate, 3, 200, 5, -25)));

        Assert.Equal(SpeechEvidenceRejection.StationaryNoise, evidence.Rejection);
    }

    [Fact]
    public void SingleStepEnvelopeWithOneTransition_IsRejectedAsNoSyllabicModulation()
    {
        // 70% at -20 dBFS, 30% at -24 dBFS (4 dB step, 1 transition): step 4
        // (run dynamic >= 3 dB) passes, step 5 (>= 2 sign changes) fails.
        var tone = SyntheticAudio.ToFloats(SyntheticAudio.Hum(Rate, 1.0, 200, 5, -20));
        var buffer = new float[Rate * 2];
        var offset = Rate / 2;
        for (var i = 0; i < tone.Length; i++)
        {
            var gain = i >= tone.Length * 7 / 10 ? Math.Pow(10, -4 / 20.0) : 1.0;
            buffer[offset + i] = (float)(tone[i] * gain);
        }

        var evidence = SpeechEvidenceGate.Evaluate(buffer);

        Assert.Equal(SpeechEvidenceRejection.NoSyllabicModulation, evidence.Rejection);
    }

    [Fact]
    public void ColouredLowFrequencyRoomTone_IsRejectedAsNoSpectralChange()
    {
        var evidence = SpeechEvidenceGate.Evaluate(
            SyntheticAudio.ToFloats(SyntheticAudio.RoomTone(
                Rate, 3, -45, 5, lowPassHz: 120, hissDbfs: -60, amHz: AmHz, amDepthDb: AmDepthDb)));

        Assert.Equal(SpeechEvidenceRejection.NoSpectralChange, evidence.Rejection);
    }

    [Theory]
    [InlineData(120, 10)]
    [InlineData(180, 5)]
    [InlineData(240, 5)]
    [InlineData(300, 5)]
    [InlineData(360, 5)]
    public void HumWithAm_IsRejectedAsNoSpectralChange(double fundamental, int harmonics)
    {
        var evidence = SpeechEvidenceGate.Evaluate(
            SyntheticAudio.ToFloats(SyntheticAudio.Hum(
                Rate, 3, fundamental, harmonics, -25, AmHz, AmDepthDb)));

        Assert.Equal(SpeechEvidenceRejection.NoSpectralChange, evidence.Rejection);
    }

    [Theory]
    [InlineData(300)]
    [InlineData(800)]
    public void PureToneWithAm_IsRejectedAsNoSpectralChange(double frequency)
    {
        // No band cutoff any more: a pure tone's descriptor is constant whatever
        // its frequency, so the spectral-shape stage rejects it.
        var evidence = SpeechEvidenceGate.Evaluate(
            SyntheticAudio.ToFloats(SyntheticAudio.PureTone(Rate, 3, frequency, -25, AmHz, AmDepthDb)));

        Assert.Equal(SpeechEvidenceRejection.NoSpectralChange, evidence.Rejection);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(20)]
    public void Tone100HzPlusHissWithAm_IsRejectedAsNoSpectralChange(int snrDb)
    {
        var evidence = SpeechEvidenceGate.Evaluate(
            SyntheticAudio.ToFloats(SyntheticAudio.TonePlusHiss(
                Rate, 3, 100, -25, snrDb, 7, AmHz, AmDepthDb)));

        Assert.Equal(SpeechEvidenceRejection.NoSpectralChange, evidence.Rejection);
    }

    [Fact]
    public void SpeechLikeSignal_IsAccepted()
    {
        var samples = SyntheticAudio.ToFloats(SyntheticAudio.SpeechLike(Rate, 3, 220, 2.0));

        Assert.True(SpeechEvidenceGate.Evaluate(samples).Accepted);
        Assert.True(
            SpeechEvidenceGate.MeasureSpectralVariability(samples) >=
            SpeechEvidenceGate.MinSpectralVariability + 0.02,
            "the time-varying generator must clear the threshold with margin");
    }

    [Fact]
    public void SpeechLikeSignalAt320Hz_IsAccepted()
    {
        var samples = SyntheticAudio.ToFloats(SyntheticAudio.SpeechLike(Rate, 3, 320, 2.0));

        Assert.True(SpeechEvidenceGate.Evaluate(samples).Accepted);
    }

    [Fact]
    public void AttenuatedSpeechLikeSignal_IsAccepted()
    {
        // The descriptor and variability are amplitude-invariant.
        var samples = SyntheticAudio.ToFloats(SyntheticAudio.SpeechLike(Rate, 3, 220, 2.0));
        var attenuated = SyntheticAudio.Attenuate(samples, 20);

        Assert.True(SpeechEvidenceGate.Evaluate(attenuated).Accepted);
    }

    [Fact]
    public void WhisperedSpeech_IsAccepted()
    {
        // High-passed noise-like, low level, no periodic pitch: the shape still
        // moves with the phonemes, so there is no voiced/pitch gate to reject it.
        var samples = SyntheticAudio.ToFloats(SyntheticAudio.WhisperLike(Rate, 3, 2.0));

        Assert.True(SpeechEvidenceGate.Evaluate(samples).Accepted);
        Assert.True(
            SpeechEvidenceGate.MeasureSpectralVariability(samples) >=
            SpeechEvidenceGate.MinSpectralVariability + 0.02);
    }

    [Fact]
    public void SpeechLikePlusLoudTransient_IsAccepted()
    {
        var samples = SyntheticAudio.ToFloats(SyntheticAudio.SpeechLike(Rate, 3, 220, 2.0));
        var burst = SyntheticAudio.ToFloats(SyntheticAudio.WhiteNoise(Rate, 0.1, -15, 9));
        // Inside a word hump, not on a word boundary, so the burst neither
        // bridges two runs nor makes a low-variability trough the probe.
        var offset = Rate * 5 / 4;
        for (var i = 0; i < burst.Length; i++)
            samples[offset + i] += burst[i];

        Assert.True(SpeechEvidenceGate.Evaluate(samples).Accepted);
    }

    [Fact]
    public void ActiveRunOneFrameBelowMinimum_IsRejectedAsNoSustainedSpeech()
    {
        var evidence = SpeechEvidenceGate.Evaluate(Burst(19));

        Assert.Equal(SpeechEvidenceRejection.NoSustainedSpeech, evidence.Rejection);
    }

    [Fact]
    public void ActiveRunAtMinimum_IsAccepted()
    {
        var evidence = SpeechEvidenceGate.Evaluate(Burst(20));

        Assert.True(evidence.Accepted);
    }

    [Fact]
    public void SingleImpulseInSilence_IsRejected()
    {
        var buffer = new float[Rate];
        buffer[Rate / 2] = 1.0f;

        Assert.False(SpeechEvidenceGate.Evaluate(buffer).Accepted);
    }

    [Fact]
    public void SameInputTwice_IsIdentical()
    {
        var samples = SyntheticAudio.ToFloats(SyntheticAudio.SpeechLike(Rate, 3, 220, 2.0));

        Assert.Equal(
            SpeechEvidenceGate.Evaluate(samples).Rejection,
            SpeechEvidenceGate.Evaluate(samples).Rejection);
    }

    [Fact]
    public void EmptyAndSubFrameSpans_AreRejectedWithoutThrowing()
    {
        Assert.Equal(SpeechEvidenceRejection.TooShort, SpeechEvidenceGate.Evaluate(ReadOnlySpan<float>.Empty).Rejection);
        Assert.Equal(SpeechEvidenceRejection.TooShort, SpeechEvidenceGate.Evaluate(new float[399]).Rejection);
        Assert.All(SpeechEvidenceGate.Descriptor(ReadOnlySpan<float>.Empty), value => Assert.Equal(0f, value));
    }

    [Fact]
    public void ZeroInput_HasNoNaN()
    {
        var zeros = new float[Rate];

        Assert.Equal(SpeechEvidenceRejection.Silent, SpeechEvidenceGate.Evaluate(zeros).Rejection);
        var variability = SpeechEvidenceGate.MeasureSpectralVariability(zeros);
        Assert.False(double.IsNaN(variability));
        Assert.Equal(0, variability);
    }

    [Theory]
    [InlineData(60, 0.642)]
    [InlineData(70, 0.697)]
    [InlineData(80, 0.742)]
    public void OnePoleHighPass_ResponseMatchesPinnedEquation(double frequency, double expectedGain)
    {
        var input = Sine(frequency, 2.0, 0.1);
        var output = SpeechEvidenceGate.OnePoleHighPass(input, SpeechEvidenceGate.HighPassHz);

        var measured = Rms(output.AsSpan(8000)) / Rms(input.AsSpan(8000));
        Assert.InRange(measured, expectedGain - 0.01, expectedGain + 0.01);
    }

    [Fact]
    public void MeasureSpectralVariability_HumIsBelowSpeech()
    {
        var hum = SpeechEvidenceGate.MeasureSpectralVariability(
            SyntheticAudio.ToFloats(SyntheticAudio.Hum(Rate, 3, 240, 6, -25, AmHz, AmDepthDb)));
        var speech = SpeechEvidenceGate.MeasureSpectralVariability(
            SyntheticAudio.ToFloats(SyntheticAudio.SpeechLike(Rate, 3, 220, 2.0)));

        Assert.True(hum < SpeechEvidenceGate.MinSpectralVariability);
        Assert.True(speech >= SpeechEvidenceGate.MinSpectralVariability + 0.02);
    }

    [Fact]
    public async Task MeasureSpectralVariability_NormalizedRealFixture_ClearsThresholdWithMargin()
    {
        var fixturesDir = Path.Combine(AppContext.BaseDirectory, "fixtures");
        var fixture = Directory.Exists(fixturesDir)
            ? Directory.GetFiles(fixturesDir)
                .FirstOrDefault(f => new[] { ".wav", ".m4a", ".mp3", ".aac", ".flac" }
                    .Contains(Path.GetExtension(f).ToLowerInvariant()))
            : null;
        if (fixture is null)
            Assert.Skip("No audio fixture present — record the expected phrase into Sancho.Tests/fixtures/.");

        var pcm = await AudioFixture.LoadAs24kMonoPcm16Async(fixture, TestContext.Current.CancellationToken);
        var raw = SyntheticAudio.ToFloats(pcm);
        var normalized = AudioFixture.NormalizeToRms(raw, -20.0);
        var attenuated = SyntheticAudio.Attenuate(normalized, 20.0);

        double Variability(float[] samples24k) => SpeechEvidenceGate.MeasureSpectralVariability(
            LocalTranscriptionService.ResampleTo16k(samples24k));

        var rawValue = Variability(raw);
        var normalizedValue = Variability(normalized);
        var attenuatedValue = Variability(attenuated);

        // Linear gain is amplitude-invariant: the three measurements agree.
        Assert.InRange(Math.Abs(rawValue - normalizedValue), 0, 0.02);
        Assert.InRange(Math.Abs(normalizedValue - attenuatedValue), 0, 0.02);
        Assert.True(
            normalizedValue >= SpeechEvidenceGate.MinSpectralVariability + 0.05,
            $"normalized speech variability {normalizedValue:F4} lacks margin");

        // The gate also accepts the exact 16 kHz buffers it will judge.
        Assert.True(SpeechEvidenceGate.Evaluate(
            LocalTranscriptionService.ResampleTo16k(normalized)).Accepted);
        Assert.True(SpeechEvidenceGate.Evaluate(
            LocalTranscriptionService.ResampleTo16k(attenuated)).Accepted);
    }

    /// <summary>
    /// A fully modulated burst whose longest active run is exactly
    /// <paramref name="frames"/> frames; a 20-frame run passes every stage,
    /// 19 frames trip the minimum-run gate.
    /// </summary>
    private static float[] Burst(int frames)
    {
        var speech = SyntheticAudio.ToFloats(SyntheticAudio.SpeechLike(Rate, 1.0, 220, 2.0));
        var length = frames * 160;
        var buffer = new float[length + 8000];
        for (var i = 0; i < length; i++)
        {
            var gain = Math.Pow(10, 5 * Math.Sin(2 * Math.PI * 8 * i / (double)Rate) / 20.0);
            buffer[i] = (float)(speech[2000 + i] * gain);
        }

        return buffer;
    }

    private static float[] Sine(double frequency, double seconds, double amplitude)
    {
        var count = (int)Math.Round(Rate * seconds);
        var samples = new float[count];
        for (var i = 0; i < count; i++)
            samples[i] = (float)(amplitude * Math.Sin(2 * Math.PI * frequency * i / Rate));
        return samples;
    }

    private static double Rms(ReadOnlySpan<float> samples)
    {
        double sum = 0;
        foreach (var sample in samples)
            sum += sample * (double)sample;
        return Math.Sqrt(sum / Math.Max(1, samples.Length));
    }
}
