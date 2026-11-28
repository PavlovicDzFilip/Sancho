namespace Sancho.Console.Transcription;

/// <summary>Why a decoded candidate was rejected.</summary>
internal enum SpeechEvidenceRejection
{
    TooShort,
    TooQuiet,
}

/// <summary>The gate's verdict for one decoded 16 kHz buffer.</summary>
internal readonly record struct SpeechEvidence(SpeechEvidenceRejection? Rejection)
{
    internal bool Accepted => Rejection is null;
}

/// <summary>
/// Pure level gate: a decoded utterance is rejected when its loudest 25 ms
/// frame is below <see cref="MinFrameLevelDb"/>. This is a single threshold on
/// input level — there is no duration, modulation, spectral-shape or
/// phrase-list condition, so short words ("Ok", "Yes") pass exactly like long
/// ones. It never inspects text and has no dependency on sherpa, logging or
/// the UI.
/// </summary>
internal static class SpeechEvidenceGate
{
    internal const int FrameSamples = 400; // 25 ms @ 16 kHz
    internal const int HopSamples = 160;   // 10 ms

    /// <summary>
    /// Quiet speech sits above this level; room tone, fan noise and hum sit
    /// below it (measured: quiet fixture peak frame -35 dBFS, room tone
    /// -42 dBFS, 240 Hz hum -41 dBFS, white noise -49 dBFS).
    /// </summary>
    internal const double MinFrameLevelDb = -40.0;

    private const double Floor = 1e-12;

    /// <summary>Accepts when any 25 ms frame reaches <see cref="MinFrameLevelDb"/>.</summary>
    internal static SpeechEvidence Evaluate(ReadOnlySpan<float> samples16k)
    {
        if (samples16k.Length < FrameSamples)
            return Reject(SpeechEvidenceRejection.TooShort);

        var loudest = double.NegativeInfinity;
        for (var start = 0; start + FrameSamples <= samples16k.Length; start += HopSamples)
        {
            double sum = 0;
            var frame = samples16k.Slice(start, FrameSamples);
            foreach (var sample in frame)
                sum += sample * (double)sample;

            var db = 10 * Math.Log10(sum / FrameSamples + Floor);
            if (db > loudest)
                loudest = db;
        }

        return double.IsFinite(loudest) && loudest >= MinFrameLevelDb
            ? new SpeechEvidence(null)
            : Reject(SpeechEvidenceRejection.TooQuiet);
    }

    private static SpeechEvidence Reject(SpeechEvidenceRejection rejection) => new(rejection);
}
