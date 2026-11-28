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
        var evidence = SpeechEvidenceGate.Evaluate(new float[Rate * 2]);

        Assert.Equal(SpeechEvidenceRejection.TooQuiet, evidence.Rejection);
    }

    [Fact]
    public void WhiteNoiseAtMinus50Dbfs_IsRejectedAsTooQuiet()
    {
        var evidence = SpeechEvidenceGate.Evaluate(
            SyntheticAudio.ToFloats(SyntheticAudio.WhiteNoise(Rate, 3, -50, 3)));

        Assert.Equal(SpeechEvidenceRejection.TooQuiet, evidence.Rejection);
    }

    [Fact]
    public void LowRoomTone_IsRejectedAsTooQuiet()
    {
        var evidence = SpeechEvidenceGate.Evaluate(
            SyntheticAudio.ToFloats(SyntheticAudio.RoomTone(
                Rate, 3, -50, 3, lowPassHz: 120, hissDbfs: -70)));

        Assert.Equal(SpeechEvidenceRejection.TooQuiet, evidence.Rejection);
    }

    [Fact]
    public void SteadyHumAtMinus50Dbfs_IsRejectedAsTooQuiet()
    {
        var evidence = SpeechEvidenceGate.Evaluate(
            SyntheticAudio.ToFloats(SyntheticAudio.Hum(Rate, 3, 240, 6, -50)));

        Assert.Equal(SpeechEvidenceRejection.TooQuiet, evidence.Rejection);
    }

    [Fact]
    public void SteadyToneAtMinus50Dbfs_IsRejectedAsTooQuiet()
    {
        var evidence = SpeechEvidenceGate.Evaluate(
            SyntheticAudio.ToFloats(SyntheticAudio.PureTone(Rate, 3, 300, -50)));

        Assert.Equal(SpeechEvidenceRejection.TooQuiet, evidence.Rejection);
    }

    [Fact]
    public void SpeechLikeSignal_IsAccepted()
    {
        var samples = SyntheticAudio.ToFloats(SyntheticAudio.SpeechLike(Rate, 3, 220, 2.0));

        Assert.True(SpeechEvidenceGate.Evaluate(samples).Accepted);
    }

    [Fact]
    public void QuietSpeechAtMinus40Dbfs_IsAccepted()
    {
        // Normal conversational speech, then 20 dB attenuation: still quiet
        // speech, still above the threshold.
        var samples = SyntheticAudio.ToFloats(SyntheticAudio.SpeechLike(Rate, 3, 220, 2.0));
        var quiet = SyntheticAudio.Attenuate(samples, 20);

        Assert.True(SpeechEvidenceGate.Evaluate(quiet).Accepted);
    }

    [Theory]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(180)]
    [InlineData(250)]
    [InlineData(350)]
    public void ShortWordAtMinus40Dbfs_IsAccepted(int milliseconds)
    {
        Assert.True(SpeechEvidenceGate.Evaluate(Word(milliseconds, -40)).Accepted);
    }

    [Fact]
    public void ShortWordInsideLongBuffer_IsAccepted()
    {
        // 10 s of digital silence with one 120 ms word at -40 dBFS: the loudest
        // frame is what matters, so the word is never averaged away.
        var word = Word(120, -40, bufferMilliseconds: 10000);

        Assert.True(SpeechEvidenceGate.Evaluate(word).Accepted);
    }

    [Fact]
    public void WordBelowThreshold_IsRejectedAsTooQuiet()
    {
        Assert.Equal(
            SpeechEvidenceRejection.TooQuiet,
            SpeechEvidenceGate.Evaluate(Word(120, -50)).Rejection);
    }

    [Fact]
    public void LoudSteadyTone_IsAccepted_AsDocumentedResidual()
    {
        // A level threshold cannot distinguish a loud tone from speech. The
        // accepted residual is recorded in ADR-0006.
        var evidence = SpeechEvidenceGate.Evaluate(
            SyntheticAudio.ToFloats(SyntheticAudio.PureTone(Rate, 3, 300, -25)));

        Assert.True(evidence.Accepted);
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
        Assert.Equal(
            SpeechEvidenceRejection.TooShort,
            SpeechEvidenceGate.Evaluate(ReadOnlySpan<float>.Empty).Rejection);
        Assert.Equal(
            SpeechEvidenceRejection.TooShort,
            SpeechEvidenceGate.Evaluate(new float[399]).Rejection);
    }

    [Fact]
    public void ZeroAndNaNInput_HaveNoUnexpectedAcceptance()
    {
        Assert.Equal(
            SpeechEvidenceRejection.TooQuiet,
            SpeechEvidenceGate.Evaluate(new float[Rate]).Rejection);

        var nan = new float[Rate];
        nan[Rate / 2] = float.NaN;
        Assert.Equal(
            SpeechEvidenceRejection.TooQuiet,
            SpeechEvidenceGate.Evaluate(nan).Rejection);
    }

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
