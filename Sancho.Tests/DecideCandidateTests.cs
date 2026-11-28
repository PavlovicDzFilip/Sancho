using Sancho.Console.Transcription;
using Xunit;
using TranscriptCandidate = Sancho.Console.Transcription.LocalTranscriptionService.TranscriptCandidate;

namespace Sancho.Tests;

/// <summary>
/// Composition of the audio level gate with the text filter: a candidate is
/// emitted only when the audio carries speech and the decoded text is real.
/// Audio rejection wins first; empty or noise-only text still drops a
/// candidate whose audio was accepted.
/// </summary>
public class DecideCandidateTests
{
    private const int Rate = 16000;

    [Fact]
    public void AcceptedAudioAndRealText_IsAcceptedWithTrimmedText()
    {
        var candidate = LocalTranscriptionService.DecideCandidate(
            "  hello world  ", SpeechAudio());

        var accepted = Assert.IsType<TranscriptCandidate.Accepted>(candidate);
        Assert.Equal("hello world", accepted.Text);
    }

    [Fact]
    public void AcceptedAudioAndEmptyText_IsRejectedAsEmptyText()
    {
        var candidate = LocalTranscriptionService.DecideCandidate("   ", SpeechAudio());

        var rejected = Assert.IsType<TranscriptCandidate.Rejected>(candidate);
        Assert.Equal(CandidateRejection.EmptyText, rejected.Reason);
    }

    [Fact]
    public void AcceptedAudioAndNoiseText_IsRejectedAsNoiseTranscript()
    {
        var candidate = LocalTranscriptionService.DecideCandidate("[BLANK_AUDIO]", SpeechAudio());

        var rejected = Assert.IsType<TranscriptCandidate.Rejected>(candidate);
        Assert.Equal(CandidateRejection.NoiseTranscript, rejected.Reason);
    }

    [Fact]
    public void QuietAudioAndRealText_IsRejectedAsTooQuietWithTrimmedTextPreserved()
    {
        var candidate = LocalTranscriptionService.DecideCandidate(
            "  hello world  ", new float[Rate]);

        var rejected = Assert.IsType<TranscriptCandidate.Rejected>(candidate);
        Assert.Equal(CandidateRejection.TooQuiet, rejected.Reason);
        Assert.Equal("hello world", rejected.Text);
    }

    [Fact]
    public void QuietAudioTakesPrecedenceOverEmptyText()
    {
        var candidate = LocalTranscriptionService.DecideCandidate("   ", new float[Rate]);

        var rejected = Assert.IsType<TranscriptCandidate.Rejected>(candidate);
        Assert.Equal(CandidateRejection.TooQuiet, rejected.Reason);
    }

    private static float[] SpeechAudio()
        => SyntheticAudio.ToFloats(SyntheticAudio.SpeechLike(Rate, 2, 220, 2.0));
}
