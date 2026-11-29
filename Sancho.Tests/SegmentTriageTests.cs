using Sancho.Console.Transcription;
using Xunit;
using SegmentDisposition = Sancho.Console.Transcription.LocalTranscriptionService.SegmentDisposition;

namespace Sancho.Tests;

/// <summary>
/// Segment triage: every announced onset gets exactly one terminal event, so a
/// segment too short to decode emits <c>CandidateDropped</c> instead of being
/// silently discarded. Pure helpers — no VAD or model.
/// </summary>
public class SegmentTriageTests
{
    private const int HalfSecondSamples = 8_000; // VadSampleRate (16 kHz) / 2

    [Fact]
    public void ClassifiesSilentWithoutAnnouncementAsSilent()
    {
        Assert.Equal(SegmentDisposition.Silent,
            LocalTranscriptionService.ClassifySegment(segmentSamples: 0, speechAnnounced: false));
    }

    [Fact]
    public void ClassifiesShortAnnouncedSegmentAsTooShort()
    {
        Assert.Equal(SegmentDisposition.TooShort,
            LocalTranscriptionService.ClassifySegment(HalfSecondSamples - 1, speechAnnounced: true));
    }

    [Fact]
    public void ClassifiesLongAnnouncedSegmentAsDecode()
    {
        Assert.Equal(SegmentDisposition.Decode,
            LocalTranscriptionService.ClassifySegment(HalfSecondSamples, speechAnnounced: true));
    }

    [Fact]
    public void TooShortDispositionEmitsCandidateDroppedAndResetsAnnouncement()
    {
        var pending = new List<float> { 0.1f, 0.2f };
        var announced = true;

        var terminal = LocalTranscriptionService.ApplySegmentDisposition(
            SegmentDisposition.TooShort, isMic: true, pending, ref announced);

        var dropped = Assert.IsType<TranscriptionEvent.CandidateDropped>(terminal);
        Assert.True(dropped.FromMic);
        Assert.Empty(pending);
        Assert.False(announced);
    }
}
