using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Behaviour-pinned tests for the level-only gate: any decoded buffer whose
/// loudest 25 ms frame reaches <see cref="SpeechEvidenceGate.MinFrameLevelDb"/>
/// is accepted, whatever its duration or shape; anything quieter is rejected.
/// </summary>
public class SpeechEvidenceGateTests
{
    private const int Rate = 16000;

    [Fact]
    public void DigitalSilence_IsRejectedAsTooQuiet()
    {
        Assert.Equal(CandidateRejection.TooQuiet, RejectionOf(new float[Rate * 2]));
    }

    [Fact]
    public void WhiteNoiseAtMinus50Dbfs_IsRejectedAsTooQuiet()
    {
        Assert.Equal(
            CandidateRejection.TooQuiet,
            RejectionOf(SyntheticAudio.ToFloats(SyntheticAudio.WhiteNoise(Rate, 3, -50, 3))));
    }

    [Fact]
    public void LowRoomTone_IsRejectedAsTooQuiet()
    {
        Assert.Equal(
            CandidateRejection.TooQuiet,
            RejectionOf(SyntheticAudio.ToFloats(SyntheticAudio.RoomTone(
                Rate, 3, -50, 3, lowPassHz: 120, hissDbfs: -70))));
    }

    [Fact]
    public void SteadyHumAtMinus50Dbfs_IsRejectedAsTooQuiet()
    {
        Assert.Equal(
            CandidateRejection.TooQuiet,
            RejectionOf(SyntheticAudio.ToFloats(SyntheticAudio.Hum(Rate, 3, 240, 6, -50))));
    }

    [Fact]
    public void SteadyToneAtMinus50Dbfs_IsRejectedAsTooQuiet()
    {
        Assert.Equal(
            CandidateRejection.TooQuiet,
            RejectionOf(SyntheticAudio.ToFloats(SyntheticAudio.PureTone(Rate, 3, 300, -50))));
    }

    [Fact]
    public void SpeechLikeSignal_IsAccepted()
    {
        AssertAccepted(SyntheticAudio.ToFloats(SyntheticAudio.SpeechLike(Rate, 3, 220, 2.0)));
    }

    [Fact]
    public void QuietSpeechAtMinus40Dbfs_IsAccepted()
    {
        // Normal conversational speech, then 20 dB attenuation: still quiet
        // speech, still above the threshold.
        var samples = SyntheticAudio.ToFloats(SyntheticAudio.SpeechLike(Rate, 3, 220, 2.0));
        var quiet = SyntheticAudio.Attenuate(samples, 20);

        AssertAccepted(quiet);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(180)]
    [InlineData(250)]
    [InlineData(350)]
    public void ShortWordAtMinus40Dbfs_IsAccepted(int milliseconds)
    {
        AssertAccepted(Word(milliseconds, -40));
    }

    [Fact]
    public void ShortWordInsideLongBuffer_IsAccepted()
    {
        // 10 s of digital silence with one 120 ms word at -40 dBFS: the loudest
        // frame is what matters, so the word is never averaged away.
        AssertAccepted(Word(120, -40, bufferMilliseconds: 10000));
    }

    [Fact]
    public void WordBelowThreshold_IsRejectedAsTooQuiet()
    {
        Assert.Equal(CandidateRejection.TooQuiet, RejectionOf(Word(120, -50)));
    }

    [Fact]
    public void LoudSteadyTone_IsAccepted_AsDocumentedResidual()
    {
        // A level threshold cannot distinguish a loud tone from speech. The
        // accepted residual is recorded in ADR-0006.
        AssertAccepted(SyntheticAudio.ToFloats(SyntheticAudio.PureTone(Rate, 3, 300, -25)));
    }

    [Fact]
    public void SameInputTwice_IsIdentical()
    {
        var samples = SyntheticAudio.ToFloats(SyntheticAudio.SpeechLike(Rate, 3, 220, 2.0));

        Assert.Equal(
            SpeechEvidenceGate.Evaluate(samples),
            SpeechEvidenceGate.Evaluate(samples));
    }

    [Fact]
    public void EmptyAndSubFrameSpans_AreRejectedWithoutThrowing()
    {
        Assert.Equal(CandidateRejection.TooShort, RejectionOf(ReadOnlySpan<float>.Empty));
        Assert.Equal(CandidateRejection.TooShort, RejectionOf(new float[399]));
    }

    [Fact]
    public void ZeroAndNaNInput_HaveNoUnexpectedAcceptance()
    {
        Assert.Equal(CandidateRejection.TooQuiet, RejectionOf(new float[Rate]));

        var nan = new float[Rate];
        nan[Rate / 2] = float.NaN;
        Assert.Equal(CandidateRejection.TooQuiet, RejectionOf(nan));
    }

    private static void AssertAccepted(ReadOnlySpan<float> samples)
        => Assert.IsType<SpeechEvidence.Accepted>(SpeechEvidenceGate.Evaluate(samples));

    private static CandidateRejection RejectionOf(ReadOnlySpan<float> samples)
        => Assert.IsType<SpeechEvidence.Rejected>(SpeechEvidenceGate.Evaluate(samples)).Reason;

    /// <summary>
    /// A deterministic vowel-like burst of <paramref name="milliseconds"/> at the
    /// requested RMS, centred in a silence buffer. The envelope and formant-ish
    /// harmonics make it representative of a spoken syllable without tuning it
    /// to any gate statistic.
    /// </summary>
    private static float[] Word(int milliseconds, double dbfs, int bufferMilliseconds = 1000)
    {
        var count = Math.Max(1, Rate * milliseconds / 1000);
        var buffer = new float[Rate * bufferMilliseconds / 1000];
        var start = (buffer.Length - count) / 2;

        var raw = new double[count];
        double sumSquares = 0;
        for (var i = 0; i < count; i++)
        {
            var t = i / (double)Rate;
            var envelope = Math.Sin(Math.PI * i / Math.Max(1, count - 1));
            envelope *= envelope;
            double sample = 0;
            for (var harmonic = 1; harmonic <= 8; harmonic++)
                sample += Math.Pow(0.6, harmonic - 1) * Math.Sin(2 * Math.PI * 140 * harmonic * t);
            raw[i] = sample * envelope;
            sumSquares += raw[i] * raw[i];
        }

        var rms = Math.Sqrt(sumSquares / count);
        var gain = rms <= double.Epsilon ? 0 : Math.Pow(10, dbfs / 20.0) / rms;
        for (var i = 0; i < count; i++)
            buffer[start + i] = (float)(raw[i] * gain);

        return buffer;
    }
}
