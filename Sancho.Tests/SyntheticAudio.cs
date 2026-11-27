namespace Sancho.Tests;

/// <summary>
/// Deterministic synthetic audio for the speech-evidence gate tests. Every
/// generator takes an explicit sample rate — the capture pipeline is 24 kHz,
/// the gate is 16 kHz — and returns little-endian PCM16.
/// </summary>
internal static class SyntheticAudio
{
    /// <summary>Digital silence.</summary>
    public static byte[] Zeros(int sampleRate, double seconds)
        => new byte[(int)Math.Round(sampleRate * seconds) * 2];

    /// <summary>Uniform white noise scaled to the requested RMS level.</summary>
    public static byte[] WhiteNoise(int sampleRate, double seconds, double dbfs, int seed)
        => ToPcm16(WhiteNoiseFloats(sampleRate, seconds, dbfs, seed));

    /// <summary>
    /// Room tone: low-passed rumble plus broadband hiss, optionally with a hum
    /// and an amplitude envelope — the "quiet idle room" the phantom transcripts
    /// came from.
    /// </summary>
    public static byte[] RoomTone(
        int sampleRate,
        double seconds,
        double dbfs,
        int seed,
        double lowPassHz = 120,
        double hissDbfs = -60,
        double humHz = 0,
        double amHz = 0,
        double amDepthDb = 0)
    {
        var sampleCount = (int)Math.Round(sampleRate * seconds);
        var rumble = WhiteNoiseFloats(sampleCount, seed);
        LowPassOnePole(rumble, lowPassHz, sampleRate);
        ScaleToRms(rumble, dbfs);

        var signal = new double[sampleCount];
        var hiss = WhiteNoiseFloats(sampleCount, seed + 1);
        ScaleToRms(hiss, hissDbfs);
        for (var i = 0; i < sampleCount; i++)
            signal[i] = rumble[i] + hiss[i];

        if (humHz > 0)
            AddTone(signal, sampleRate, humHz, dbfs);
        ApplyAmplitudeEnvelope(signal, sampleRate, amHz, amDepthDb);

        return ToPcm16(signal);
    }

    /// <summary>A hum: a fundamental plus harmonics with 1/n amplitudes, optionally AM'd.</summary>
    public static byte[] Hum(
        int sampleRate,
        double seconds,
        double fundamentalHz,
        int harmonics,
        double dbfs,
        double amHz = 0,
        double amDepthDb = 0)
    {
        var sampleCount = (int)Math.Round(sampleRate * seconds);
        var signal = new double[sampleCount];
        for (var harmonic = 1; harmonic <= harmonics; harmonic++)
        {
            var frequency = harmonic * fundamentalHz;
            if (frequency >= sampleRate / 2.0)
                break;
            var amplitude = 1.0 / harmonic;
            for (var i = 0; i < sampleCount; i++)
                signal[i] += amplitude * Math.Sin(2 * Math.PI * frequency * i / sampleRate);
        }

        ScaleToRms(signal, dbfs);
        ApplyAmplitudeEnvelope(signal, sampleRate, amHz, amDepthDb);
        return ToPcm16(signal);
    }

    /// <summary>A pure sine tone, optionally AM'd.</summary>
    public static byte[] PureTone(
        int sampleRate,
        double seconds,
        double freqHz,
        double dbfs,
        double amHz = 0,
        double amDepthDb = 0)
    {
        var sampleCount = (int)Math.Round(sampleRate * seconds);
        var signal = new double[sampleCount];
        AddTone(signal, sampleRate, freqHz, dbfs);
        ApplyAmplitudeEnvelope(signal, sampleRate, amHz, amDepthDb);
        return ToPcm16(signal);
    }

    /// <summary>A low tone plus broadband hiss at a fixed SNR, optionally AM'd.</summary>
    public static byte[] TonePlusHiss(
        int sampleRate,
        double seconds,
        double toneHz,
        double toneDbfs,
        double snrDb,
        int seed,
        double amHz = 0,
        double amDepthDb = 0)
    {
        var sampleCount = (int)Math.Round(sampleRate * seconds);
        var signal = new double[sampleCount];
        AddTone(signal, sampleRate, toneHz, toneDbfs);

        var hiss = WhiteNoiseFloats(sampleCount, seed);
        ScaleToRms(hiss, toneDbfs - snrDb);
        for (var i = 0; i < sampleCount; i++)
            signal[i] += hiss[i];

        ApplyAmplitudeEnvelope(signal, sampleRate, amHz, amDepthDb);
        return ToPcm16(signal);
    }

    private static readonly double[][] Vowels =
    [
        [730, 1090, 2440],
        [530, 1840, 2480],
        [270, 2290, 3010],
        [570, 840, 2410],
        [300, 870, 2240],
    ];

    private static readonly double[] FormantWidths = [120, 180, 220];

    /// <summary>
    /// Speech-like voiced audio whose spectrum genuinely changes inside a
    /// single active run: each word carries four phonemes with different vowel
    /// formants, a stepping F0 contour and a short noise burst at every phoneme
    /// onset, under a raised-cosine word envelope. The per-phoneme changes are
    /// what the spectral-variability stage measures, so the acceptance test is
    /// not a threshold-tuned constant tone. Used to prove voiced speech is
    /// accepted.
    /// </summary>
    public static byte[] SpeechLike(int sampleRate, double seconds, double f0Hz, double syllableHz)
    {
        var sampleCount = (int)Math.Round(sampleRate * seconds);
        var signal = new double[sampleCount];
        var wordLength = Math.Max(1, (int)Math.Round(sampleRate / Math.Max(0.1, syllableHz)));
        var phonemeLength = Math.Max(1, wordLength / 6);
        var rng = new Random(11);

        var word = 0;
        for (var wordStart = 0; wordStart < sampleCount; wordStart += wordLength, word++)
        {
            var wordEnd = Math.Min(wordStart + wordLength, sampleCount);
            var phoneme = 0;
            for (var phonemeStart = wordStart; phonemeStart < wordEnd; phonemeStart += phonemeLength, phoneme++)
            {
                var phonemeEnd = Math.Min(phonemeStart + phonemeLength, wordEnd);
                var vowel = Vowels[(word * 6 + phoneme) % Vowels.Length];
                var f0 = f0Hz * (1 + 0.12 * Math.Sin(2 * Math.PI * (word * 6 + phoneme) * 0.37));
                var maxHarmonic = Math.Min(60, (int)(sampleRate / 2.0 / Math.Max(40, f0)));
                var burstLength = Math.Min(phonemeEnd - phonemeStart, sampleRate / 65); // ~15 ms onset

                for (var i = phonemeStart; i < phonemeEnd; i++)
                {
                    var wordFraction = (i - wordStart) / (double)Math.Max(1, wordEnd - wordStart);
                    var envelope = 0.1 + 0.9 * 0.5 * (1 - Math.Cos(2 * Math.PI * wordFraction));
                    double sample = 0;
                    for (var harmonic = 1; harmonic <= maxHarmonic; harmonic++)
                    {
                        var frequency = harmonic * f0;
                        if (frequency >= sampleRate / 2.0)
                            break;
                        var weight = 0.03;
                        for (var formant = 0; formant < vowel.Length; formant++)
                            weight += (1.0 - 0.2 * formant)
                                      * Math.Exp(-Math.Pow((frequency - vowel[formant]) / FormantWidths[formant], 2));
                        sample += weight * Math.Sin(2 * Math.PI * frequency * i / sampleRate + harmonic * 0.3);
                    }

                    signal[i] += envelope * sample;
                    if (i - phonemeStart < burstLength)
                    {
                        var burstEnvelope = 1 - (i - phonemeStart) / (double)burstLength;
                        signal[i] += 1.4 * burstEnvelope * (rng.NextDouble() * 2 - 1);
                    }
                }
            }
        }

        ScaleToRms(signal, -20.0);
        return ToPcm16(signal);
    }

    /// <summary>
    /// Whisper-like unvoiced audio: a different band-limited noise per phoneme
    /// (so the shape changes inside one word) under a word envelope, at a low
    /// level. Used to prove whispered speech (no periodic pitch) is accepted.
    /// </summary>
    public static byte[] WhisperLike(int sampleRate, double seconds, double syllableHz)
    {
        var sampleCount = (int)Math.Round(sampleRate * seconds);
        var signal = new double[sampleCount];
        var wordLength = Math.Max(1, (int)Math.Round(sampleRate / Math.Max(0.1, syllableHz)));
        var phonemeLength = Math.Max(1, wordLength / 8);
        double[] bands = [400, 800, 1200, 1800, 2400, 3200, 4000, 5000];
        var rng = new Random(23);

        var word = 0;
        for (var wordStart = 0; wordStart < sampleCount; wordStart += wordLength, word++)
        {
            var wordEnd = Math.Min(wordStart + wordLength, sampleCount);
            var phoneme = 0;
            for (var phonemeStart = wordStart; phonemeStart < wordEnd; phonemeStart += phonemeLength, phoneme++)
            {
                var phonemeEnd = Math.Min(phonemeStart + phonemeLength, wordEnd);
                // A distinctly different noise band per phoneme keeps the
                // spectral shape moving inside one active run.
                var center = bands[(word * 8 + phoneme) % bands.Length];
                var noise = new double[phonemeEnd - phonemeStart];
                for (var i = 0; i < noise.Length; i++)
                    noise[i] = rng.NextDouble() * 2 - 1;
                var filtered = BandPass(noise, center, 1.0, sampleRate);

                for (var i = 0; i < filtered.Length; i++)
                {
                    var global = phonemeStart + i;
                    var wordFraction = (global - wordStart) / (double)Math.Max(1, wordEnd - wordStart);
                    var envelope = 0.1 + 0.9 * 0.5 * (1 - Math.Cos(2 * Math.PI * wordFraction));
                    signal[global] += filtered[i] * envelope;
                }
            }
        }

        ScaleToRms(signal, -35.0);
        return ToPcm16(signal);
    }

    /// <summary>RBJ constant-peak 0 dB band-pass (test-only).</summary>
    private static double[] BandPass(double[] input, double centerHz, double q, int sampleRate)
    {
        var w0 = 2 * Math.PI * centerHz / sampleRate;
        var cosine = Math.Cos(w0);
        var alpha = Math.Sin(w0) / (2 * q);
        var a0 = 1 + alpha;
        double b0 = alpha / a0, b2 = -alpha / a0, a1 = -2 * cosine / a0, a2 = (1 - alpha) / a0;
        var output = new double[input.Length];
        double x1 = 0, x2 = 0, y1 = 0, y2 = 0;
        for (var i = 0; i < input.Length; i++)
        {
            var x0 = input[i];
            var y0 = b0 * x0 + b2 * x2 - a1 * y1 - a2 * y2;
            output[i] = y0;
            x2 = x1;
            x1 = x0;
            y2 = y1;
            y1 = y0;
        }

        return output;
    }

    /// <summary>Converts PCM16 to normalized floats.</summary>
    public static float[] ToFloats(byte[] pcm16)
    {
        var samples = new float[pcm16.Length / 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = BitConverter.ToInt16(pcm16, i * 2) / 32768f;
        return samples;
    }

    /// <summary>Converts normalized floats to little-endian PCM16, clamping to full scale.</summary>
    public static byte[] ToPcm16(float[] samples)
    {
        var pcm = new byte[samples.Length * 2];
        for (var i = 0; i < samples.Length; i++)
        {
            var value = (short)(Math.Clamp(samples[i], -1f, 1f) * short.MaxValue);
            pcm[i * 2] = (byte)(value & 0xFF);
            pcm[i * 2 + 1] = (byte)((value >> 8) & 0xFF);
        }

        return pcm;
    }

    /// <summary>Scales a normalized signal by <paramref name="db"/> decibels (positive = quieter).</summary>
    public static float[] Attenuate(float[] samples, double db)
    {
        var gain = (float)Math.Pow(10, -db / 20.0);
        var result = new float[samples.Length];
        for (var i = 0; i < samples.Length; i++)
            result[i] = samples[i] * gain;
        return result;
    }

    private static double[] WhiteNoiseFloats(int sampleCount, int seed)
    {
        var rng = new Random(seed);
        var samples = new double[sampleCount];
        for (var i = 0; i < sampleCount; i++)
            samples[i] = rng.NextDouble() * 2 - 1;
        return samples;
    }

    private static double[] WhiteNoiseFloats(int sampleRate, double seconds, double dbfs, int seed)
    {
        var samples = WhiteNoiseFloats((int)Math.Round(sampleRate * seconds), seed);
        ScaleToRms(samples, dbfs);
        return samples;
    }

    private static void AddTone(double[] signal, int sampleRate, double frequency, double dbfs)
    {
        var amplitude = Math.Sqrt(2) * Math.Pow(10, dbfs / 20.0); // RMS = 10^(dbfs/20)
        for (var i = 0; i < signal.Length; i++)
            signal[i] += amplitude * Math.Sin(2 * Math.PI * frequency * i / sampleRate);
    }

    private static void ScaleToRms(double[] samples, double dbfs)
    {
        double sum = 0;
        foreach (var sample in samples)
            sum += sample * sample;
        var rms = Math.Sqrt(sum / Math.Max(1, samples.Length));
        if (rms <= double.Epsilon)
            return;
        var gain = Math.Pow(10, dbfs / 20.0) / rms;
        for (var i = 0; i < samples.Length; i++)
            samples[i] *= gain;
    }

    private static void LowPassOnePole(double[] samples, double cutoffHz, int sampleRate)
    {
        var alpha = 1 - Math.Exp(-2 * Math.PI * cutoffHz / sampleRate);
        var previous = 0.0;
        for (var i = 0; i < samples.Length; i++)
        {
            previous += alpha * (samples[i] - previous);
            samples[i] = previous;
        }
    }

    private static void ApplyAmplitudeEnvelope(double[] samples, int sampleRate, double amHz, double amDepthDb)
    {
        if (amHz <= 0 || amDepthDb == 0)
            return;
        for (var i = 0; i < samples.Length; i++)
        {
            var envelopeDb = amDepthDb / 2 * Math.Sin(2 * Math.PI * amHz * i / sampleRate);
            samples[i] *= Math.Pow(10, envelopeDb / 20.0);
        }
    }

    private static byte[] ToPcm16(double[] samples)
    {
        var floats = new float[samples.Length];
        for (var i = 0; i < samples.Length; i++)
            floats[i] = (float)samples[i];
        return ToPcm16(floats);
    }
}
