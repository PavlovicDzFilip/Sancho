using System.Buffers.Binary;
using NAudio.Dsp;
using NAudio.Wave;

namespace Sancho.Audio;

// Turns audio in a device's format into 16 kHz mono frames. Samples that don't fill a frame wait for the next call.
internal sealed class FrameConverter
{
    private readonly SampleKind _kind;
    private readonly int _channels;
    private readonly int _blockAlign;
    private readonly int _bytesPerSample;
    private readonly int _sourceRate;
    private readonly long _timestampFrequency;
    private readonly WdlResampler? _resampler;
    private readonly List<float> _pending = [];

    // The end time of the newest sample, in timestamp units.
    private long _end;

    public FrameConverter(WaveFormat format, long timestampFrequency, long startedAt)
    {
        var standard = format is WaveFormatExtensible extensible ? extensible.ToStandardWaveFormat() : format;
        _kind = (standard.Encoding, standard.BitsPerSample) switch
        {
            (WaveFormatEncoding.IeeeFloat, 32) => SampleKind.Float32,
            (WaveFormatEncoding.Pcm, 16) => SampleKind.Pcm16,
            (WaveFormatEncoding.Pcm, 24) => SampleKind.Pcm24,
            (WaveFormatEncoding.Pcm, 32) => SampleKind.Pcm32,
            _ => throw new NotSupportedException($"Sancho can't capture {standard.Encoding} {standard.BitsPerSample}-bit audio."),
        };
        _channels = standard.Channels;
        _blockAlign = standard.BlockAlign;
        _bytesPerSample = standard.BitsPerSample / 8;
        _sourceRate = standard.SampleRate;
        _timestampFrequency = timestampFrequency;
        _end = startedAt;

        if (_sourceRate != AudioFrame.SampleRate)
        {
            _resampler = new WdlResampler();
            _resampler.SetMode(true, 2, false);
            _resampler.SetFilterParms();
            _resampler.SetFeedMode(true);
            _resampler.SetRates(_sourceRate, AudioFrame.SampleRate);
        }
    }

    // Returns the frames this buffer completes. A buffer with no whole block changes nothing, not even the end time.
    public IReadOnlyList<AudioFrame> Convert(ReadOnlySpan<byte> buffer, bool silent, long arrivedAt)
    {
        int blocks = buffer.Length / _blockAlign;
        if (blocks == 0)
        {
            return [];
        }

        // Silence still goes through the resampler, so it takes the same time as audio does.
        float[] mono = silent ? new float[blocks] : Decode(buffer, blocks);
        _pending.AddRange(_resampler is { } resampler ? Resample(resampler, mono) : mono);
        _end = arrivedAt;
        return TakeFrames();
    }

    // Fills the time up to until with silence, for when no audio arrived. Returns the frames it completes.
    public IReadOnlyList<AudioFrame> FillSilence(long until)
    {
        // After a long gap, such as a laptop that slept, a second of silence is enough to end any speech; the rest of the gap stays empty.
        int count = (int)Math.Min((until - _end) * AudioFrame.SampleRate / _timestampFrequency, AudioFrame.SampleRate);
        if (count <= 0)
        {
            return [];
        }

        _pending.AddRange(new float[count]);
        _end = until;
        return TakeFrames();
    }

    private float[] Decode(ReadOnlySpan<byte> buffer, int blocks)
    {
        var mono = new float[blocks];
        for (int block = 0; block < blocks; block++)
        {
            float sum = 0;
            for (int channel = 0; channel < _channels; channel++)
            {
                sum += ReadSample(buffer.Slice(block * _blockAlign + channel * _bytesPerSample, _bytesPerSample));
            }

            mono[block] = sum / _channels;
        }

        return mono;
    }

    private float ReadSample(ReadOnlySpan<byte> bytes) => _kind switch
    {
        SampleKind.Float32 => BinaryPrimitives.ReadSingleLittleEndian(bytes),
        SampleKind.Pcm16 => BinaryPrimitives.ReadInt16LittleEndian(bytes) / 32768f,
        SampleKind.Pcm24 => ReadInt24(bytes) / 8388608f,
        _ => BinaryPrimitives.ReadInt32LittleEndian(bytes) / 2147483648f,
    };

    // Moves the three bytes to the top of an int, so shifting back down sign-extends them.
    private static int ReadInt24(ReadOnlySpan<byte> bytes) => (bytes[0] << 8 | bytes[1] << 16 | bytes[2] << 24) >> 8;

    private float[] Resample(WdlResampler resampler, float[] mono)
    {
        int maxOut = (int)Math.Ceiling(mono.Length * (double)AudioFrame.SampleRate / _sourceRate) + 16;
        int count = resampler.ResamplePrepare(mono.Length, 1, out Span<float> input);
        mono.AsSpan().CopyTo(input);
        var output = new float[maxOut];
        int produced = resampler.ResampleOut(output, count, maxOut, 1);
        return output[..produced];
    }

    // Cuts every whole frame off the front of the pending samples. The newest pending sample ends at _end.
    private List<AudioFrame> TakeFrames()
    {
        var frames = new List<AudioFrame>();
        int start = 0;
        while (_pending.Count - start >= AudioFrame.Length)
        {
            var samples = new float[AudioFrame.Length];
            _pending.CopyTo(start, samples, 0, AudioFrame.Length);
            float level = 0;
            foreach (float sample in samples)
            {
                level = MathF.Max(level, MathF.Abs(sample));
            }

            // How many samples from this frame's first one to the end of the pending buffer.
            long behind = _pending.Count - start;
            frames.Add(new AudioFrame(_end - behind * _timestampFrequency / AudioFrame.SampleRate, samples, level));
            start += AudioFrame.Length;
        }

        _pending.RemoveRange(0, start);
        return frames;
    }

    private enum SampleKind
    {
        Float32,
        Pcm16,
        Pcm24,
        Pcm32,
    }
}
