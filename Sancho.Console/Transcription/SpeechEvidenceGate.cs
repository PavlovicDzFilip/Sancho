namespace Sancho.Console.Transcription;

internal enum CandidateRejection
{
    TooShort,


    TooQuiet,


    EmptyText,


    NoiseTranscript
}

internal abstract record SpeechEvidence
{
    private SpeechEvidence()
    {
    }


    internal sealed record Accepted : SpeechEvidence;


    internal sealed record Rejected(CandidateRejection Reason) : SpeechEvidence;
}

internal static class SpeechEvidenceGate
{
    internal const int FrameSamples = 400;
    internal const int HopSamples = 160;


    internal const double MinFrameLevelDb = -40.0;

    private const double Floor = 1e-12;


    internal static SpeechEvidence Evaluate(ReadOnlySpan<float> samples16K)
    {
        if (samples16K.Length < FrameSamples)
            return new SpeechEvidence.Rejected(CandidateRejection.TooShort);

        var loudest = double.NegativeInfinity;
        for (var start = 0; start + FrameSamples <= samples16K.Length; start += HopSamples)
        {
            double sum = 0;
            var frame = samples16K.Slice(start, FrameSamples);
            foreach (var sample in frame)
                sum += sample * (double)sample;

            var db = 10 * Math.Log10(sum / FrameSamples + Floor);
            if (db > loudest)
                loudest = db;
        }

        return double.IsFinite(loudest) && loudest >= MinFrameLevelDb
            ? new SpeechEvidence.Accepted()
            : new SpeechEvidence.Rejected(CandidateRejection.TooQuiet);
    }
}