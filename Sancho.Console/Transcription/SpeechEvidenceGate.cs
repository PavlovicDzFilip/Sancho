namespace Sancho.Console.Transcription;

/// <summary>
/// Why a decoded candidate was rejected. Audio reasons are produced by
/// <see cref="SpeechEvidenceGate"/>; text reasons come from the existing
/// <see cref="LocalTranscriptionService.IsNoiseTranscript"/> filter.
/// </summary>
internal enum SpeechEvidenceRejection
{
    TooShort,
    Silent,
    StationaryNoise,
    NoSustainedSpeech,
    NoSyllabicModulation,
    NoSpectralChange,
}

/// <summary>The gate's verdict for one decoded 16 kHz buffer.</summary>
internal readonly record struct SpeechEvidence(SpeechEvidenceRejection? Rejection)
{
    internal bool Accepted => Rejection is null;
}

/// <summary>
/// Pure audio-evidence gate: decides whether one decoded 16 kHz window
/// contains enough speech-like evidence to accept a transcript candidate.
/// It never inspects text (the text filter stays in
/// <see cref="LocalTranscriptionService.IsNoiseTranscript"/>) and has no
/// dependency on sherpa, logging or the UI.
/// </summary>
/// <remarks>
/// The decision is layered, each stage cheap and biased toward rejection:
/// digital silence, stationary noise, a click too short to be speech, a
/// flat envelope with no syllabic modulation, and finally whether the
/// short-time spectrum actually changes over the utterance. The last stage
/// measures change, not absolute high-band energy: speech moves its
/// short-lag autocorrelation and zero-crossing rate as phonemes and formants
/// change, while a steady or amplitude-modulated hum, a pure tone and
/// stationary room tone keep a constant normalized spectral shape. Every
/// relative test is amplitude-invariant, so a quiet utterance is accepted
/// like a loud one.
/// </remarks>
internal static class SpeechEvidenceGate
{
    // Level statistics — 25 ms frames, 10 ms hop.
    internal const int FrameSamples = 400;
    internal const int HopSamples = 160;
    internal const int MaxStatFrames = 8192;
    internal const double AbsoluteFloorDb = -65.0;
    internal const double ActiveMarginDb = 6.0;
    internal const double MinContrastDb = 6.0;
    internal const int MinActiveRunFrames = 20;
    internal const double MinRunDynamicDb = 3.0;
    internal const int ProbeBlockFrames = 5;
    internal const int MinModulationBlocks = 2;

    // Spectral-shape variability — descriptor and threshold.
    internal const double HighPassHz = 70.0;
    internal static readonly int[] DescriptorLags = [1, 2, 4, 8, 16, 32, 64, 128, 200];
    internal const int DescriptorSize = 10;
    internal const int MaxProbeFrames = 256;
    internal const double MinSpectralVariability = 0.11; // frozen by the calibration procedure

    private const int VadSampleRate = 16000;
    private const double Epsilon = 1e-12;

    /// <summary>Decides whether a decoded 16 kHz window contains speech-like evidence.</summary>
    internal static SpeechEvidence Evaluate(ReadOnlySpan<float> samples16k)
    {
        if (samples16k.Length < FrameSamples)
            return Reject(SpeechEvidenceRejection.TooShort);

        var db = FrameLevels(samples16k, out _);

        var floor = Percentile(db, 0.10);
        var peak = Percentile(db, 0.95);
        if (peak < AbsoluteFloorDb)
            return Reject(SpeechEvidenceRejection.Silent);
        if (peak - floor < MinContrastDb)
            return Reject(SpeechEvidenceRejection.StationaryNoise);

        // The run threshold is relative to the floor, not additionally clamped to
        // AbsoluteFloorDb: that absolute clamp cuts into quiet speech and makes the
        // decision level-dependent (raw -49 dBFS speech was dropped while the same
        // audio normalized was accepted). AbsoluteFloorDb still backs the Silent
        // check above, so sub -65 dBFS audio is never treated as speech.
        var activeThreshold = floor + ActiveMarginDb;
        var (runStart, runLength) = LongestActiveRun(db, activeThreshold);
        if (runLength < MinActiveRunFrames)
            return Reject(SpeechEvidenceRejection.NoSustainedSpeech);

        var run = db.AsSpan(runStart, runLength);
        var runLow = Percentile(run, 0.10);
        var runMid = Percentile(run, 0.50);
        if (runMid - runLow < MinRunDynamicDb)
            return Reject(SpeechEvidenceRejection.StationaryNoise);

        var midpoint = (runLow + runMid) / 2;
        if (SignChanges(run, midpoint) < MinModulationBlocks)
            return Reject(SpeechEvidenceRejection.NoSyllabicModulation);

        var (probeStart, probeCount) = SelectProbe(db, runStart, runLength);
        var probe = samples16k.Slice(
            probeStart * HopSamples, (probeCount - 1) * HopSamples + FrameSamples);

        if (MeasureSpectralVariability(probe) < MinSpectralVariability)
            return Reject(SpeechEvidenceRejection.NoSpectralChange);

        return new SpeechEvidence(null);
    }

    /// <summary>
    /// Mean over the descriptor's components of the mean absolute deviation
    /// about the component median across the probe's 25 ms frames. This is
    /// the calibration statistic (MeanAD, not the median absolute deviation):
    /// speech's short-time spectral shape moves, a steady/AM hum or stationary
    /// room tone does not. Frame 0 is skipped so the 70 Hz high-pass startup
    /// cannot inflate the stationary case. Amplitude-invariant.
    /// </summary>
    internal static double MeasureSpectralVariability(ReadOnlySpan<float> probe16k)
    {
        var hp = OnePoleHighPass(probe16k, HighPassHz);
        var frameCount = hp.Length < FrameSamples ? 0 : 1 + (hp.Length - FrameSamples) / HopSamples;
        if (frameCount <= 1)
            return 0;

        var vectors = new float[frameCount - 1][];
        for (var frameIndex = 1; frameIndex < frameCount; frameIndex++)
            vectors[frameIndex - 1] = Descriptor(hp.AsSpan(frameIndex * HopSamples, FrameSamples));

        double total = 0;
        var values = new float[vectors.Length];
        for (var component = 0; component < DescriptorSize; component++)
        {
            for (var i = 0; i < vectors.Length; i++)
                values[i] = vectors[i][component];
            var median = Median(values);
            double deviation = 0;
            foreach (var value in values)
                deviation += Math.Abs(value - median);
            total += deviation / values.Length;
        }

        return total / DescriptorSize;
    }

    /// <summary>
    /// Amplitude-invariant 10-component fingerprint of one frame: short-lag
    /// normalized autocorrelations at <see cref="DescriptorLags"/> plus the
    /// zero-crossing rate. A frame with no energy yields zeros.
    /// </summary>
    internal static float[] Descriptor(ReadOnlySpan<float> frame)
    {
        var descriptor = new float[DescriptorSize];
        double energy = 0;
        foreach (var sample in frame)
            energy += sample * (double)sample;
        if (energy <= Epsilon || frame.Length < 2)
            return descriptor;

        for (var c = 0; c < DescriptorLags.Length; c++)
        {
            var lag = DescriptorLags[c];
            if (lag >= frame.Length)
                continue;
            double correlation = 0;
            for (var i = 0; i < frame.Length - lag; i++)
                correlation += frame[i] * (double)frame[i + lag];
            descriptor[c] = (float)(correlation / energy);
        }

        var crossings = 0;
        for (var i = 1; i < frame.Length; i++)
        {
            if ((frame[i - 1] >= 0) != (frame[i] >= 0))
                crossings++;
        }

        descriptor[DescriptorSize - 1] = (float)crossings / (frame.Length - 1);
        return descriptor;
    }

    /// <summary>Frame energies in dBFS (25 ms frames, 10 ms hop).</summary>
    private static double[] FrameLevels(ReadOnlySpan<float> samples, out int frameCount)
    {
        frameCount = 1 + (samples.Length - FrameSamples) / HopSamples;
        var levels = new double[frameCount];
        for (var frameIndex = 0; frameIndex < frameCount; frameIndex++)
        {
            var frame = samples.Slice(frameIndex * HopSamples, FrameSamples);
            double sum = 0;
            foreach (var sample in frame)
                sum += sample * (double)sample;
            levels[frameIndex] = 10 * Math.Log10(sum / FrameSamples + Epsilon);
        }

        return levels;
    }

    /// <summary>
    /// Nearest-rank percentile over a deterministic stride-subsample (capped at
    /// <see cref="MaxStatFrames"/>) so a 10-minute buffer stays cheap.
    /// </summary>
    private static double Percentile(ReadOnlySpan<double> values, double fraction)
    {
        if (values.Length == 0)
            return 0;

        var stride = Math.Max(1, (int)Math.Ceiling(values.Length / (double)MaxStatFrames));
        var count = (values.Length + stride - 1) / stride;
        var sample = new double[count];
        for (int i = 0, j = 0; i < values.Length; i += stride, j++)
            sample[j] = values[i];

        Array.Sort(sample);
        var index = (int)Math.Round(fraction * (sample.Length - 1), MidpointRounding.AwayFromZero);
        return sample[Math.Clamp(index, 0, sample.Length - 1)];
    }

    private static (int Start, int Length) LongestActiveRun(double[] levels, double threshold)
    {
        int bestStart = 0, bestLength = 0, currentStart = 0, currentLength = 0;
        for (var i = 0; i < levels.Length; i++)
        {
            if (levels[i] >= threshold)
            {
                if (currentLength == 0)
                    currentStart = i;
                currentLength++;
                if (currentLength > bestLength)
                {
                    bestLength = currentLength;
                    bestStart = currentStart;
                }
            }
            else
            {
                currentLength = 0;
            }
        }

        return (bestStart, bestLength);
    }

    /// <summary>Counts transitions across the run's per-block mean level around the midpoint.</summary>
    private static int SignChanges(ReadOnlySpan<double> runLevels, double midpoint)
    {
        var changes = 0;
        var previous = false;
        var hasPrevious = false;
        for (var start = 0; start < runLevels.Length; start += ProbeBlockFrames)
        {
            var end = Math.Min(start + ProbeBlockFrames, runLevels.Length);
            var sum = 0.0;
            for (var i = start; i < end; i++)
                sum += runLevels[i];
            var above = sum / (end - start) > midpoint;
            if (hasPrevious && above != previous)
                changes++;
            previous = above;
            hasPrevious = true;
        }

        return changes;
    }

    /// <summary>
    /// The whole active run when short enough, otherwise the loudest contiguous
    /// <see cref="MaxProbeFrames"/> window inside it.
    /// </summary>
    private static (int Start, int Count) SelectProbe(double[] levels, int runStart, int runLength)
    {
        if (runLength <= MaxProbeFrames)
            return (runStart, runLength);

        var windowSum = 0.0;
        for (var i = 0; i < MaxProbeFrames; i++)
            windowSum += levels[runStart + i];

        var bestStart = runStart;
        var bestSum = windowSum;
        for (var start = runStart + 1; start + MaxProbeFrames <= runStart + runLength; start++)
        {
            windowSum += levels[start + MaxProbeFrames - 1] - levels[start - 1];
            if (windowSum > bestSum)
            {
                bestSum = windowSum;
                bestStart = start;
            }
        }

        return (bestStart, MaxProbeFrames);
    }

    private static double Median(ReadOnlySpan<float> values)
    {
        var sorted = values.ToArray();
        Array.Sort(sorted);
        var middle = sorted.Length / 2;
        return sorted.Length % 2 == 1
            ? sorted[middle]
            : (sorted[middle - 1] + (double)sorted[middle]) / 2;
    }

    /// <summary>One-pole high-pass with state zero (<c>x[-1] = x[0]</c>, <c>y[0] = x[0]</c>).</summary>
    internal static float[] OnePoleHighPass(ReadOnlySpan<float> input, double cutoffHz)
    {
        var output = new float[input.Length];
        if (input.Length == 0)
            return output;

        var a = (float)Math.Exp(-2 * Math.PI * cutoffHz / VadSampleRate);
        output[0] = input[0];
        for (var i = 1; i < input.Length; i++)
            output[i] = a * (output[i - 1] + input[i] - input[i - 1]);
        return output;
    }

    private static SpeechEvidence Reject(SpeechEvidenceRejection rejection) => new(rejection);
}
