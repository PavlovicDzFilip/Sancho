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
    public void EverySegmentDispositionIsHandled()
    {
        // A new disposition must be added to ApplySegmentDisposition; this pin
        // fails before the switch's throwing default could only fail at runtime.
        var dispositions = Enum.GetValues<SegmentDisposition>().OrderBy(value => value).ToArray();
        var expected = new[] { SegmentDisposition.Silent, SegmentDisposition.TooShort, SegmentDisposition.Decode }
            .OrderBy(value => value)
            .ToArray();
        Assert.Equal(expected, dispositions);

        foreach (var disposition in dispositions)
        {
            var pending = new List<float>();
            var announced = true;
            var terminal = LocalTranscriptionService.ApplySegmentDisposition(
                disposition, isMic: true, pending, ref announced);

            if (disposition is SegmentDisposition.TooShort)
                Assert.IsType<TranscriptionEvent.CandidateDropped>(terminal);
            else
                Assert.Null(terminal);
        }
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
