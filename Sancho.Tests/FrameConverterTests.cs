using System.Buffers.Binary;
using NAudio.Wave;
using Sancho.Audio;

namespace Sancho.Tests;

public class FrameConverterTests
{
    [Fact]
    public void Convert_48kHzStereoFloat_GivesMono16kHzFrames()
    {
        var converter = new FrameConverter(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), 16000, 0);

        var frames = converter.Convert(StereoSine(24000), silent: false, arrivedAt: 0);

        Assert.InRange(frames.Count, 14, 15);
        Assert.All(frames, frame => Assert.Equal(AudioFrame.Length, frame.Samples.Length));
        float[] middle = frames.Skip(2).SkipLast(2).SelectMany(frame => frame.Samples).ToArray();
        Assert.All(middle, sample => Assert.InRange(MathF.Abs(sample), 0f, 0.45f));
        float peak = middle.Select(sample => MathF.Abs(sample)).Max();
        Assert.InRange(peak, 0.35f, 0.45f);

        // A sine crosses zero twice per cycle, so half the sign changes are cycles.
        float[] all = frames.SelectMany(frame => frame.Samples).ToArray();
        int changes = 0;
        for (int i = 1; i < all.Length; i++)
        {
            if ((all[i - 1] < 0) != (all[i] < 0))
            {
                changes++;
            }
        }

        double hertz = changes / 2.0 / (all.Length / 16000.0);
        Assert.InRange(hertz, 900.0, 1100.0);
    }

    [Fact]
    public void Convert_ExtensibleFloat_ConvertsLikePlainFloat()
    {
        byte[] input = StereoSine(24000);
        var plain = new FrameConverter(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), 16000, 0).Convert(input, silent: false, arrivedAt: 0);

        var extensible = new FrameConverter(new WaveFormatExtensible(48000, 32, 2), 16000, 0).Convert(input, silent: false, arrivedAt: 0);

        Assert.Equal(plain.Count, extensible.Count);
        for (int i = 0; i < plain.Count; i++)
        {
            Assert.Equal(plain[i].Samples, extensible[i].Samples);
        }
    }

    [Fact]
    public void Convert_Pcm16Mono16kHz_PassesSamplesThrough()
    {
        var converter = new FrameConverter(new WaveFormat(16000, 16, 1), 16000, 0);
        short[] values = Enumerable.Range(0, AudioFrame.Length).Select(i => (short)(i * 61 - 15000)).ToArray();

        AudioFrame frame = Assert.Single(converter.Convert(Pcm16(values), silent: false, arrivedAt: AudioFrame.Length));

        for (int i = 0; i < values.Length; i++)
        {
            Assert.Equal(values[i] / 32768f, frame.Samples[i]);
        }
    }

    [Fact]
    public void Convert_Pcm24Stereo16kHz_AveragesTheChannels()
    {
        // Left is +0.5 and right is -0.25 in every block, so each mono sample is 0.125.
        byte[] bytes = new byte[AudioFrame.Length * 6];
        for (int block = 0; block < AudioFrame.Length; block++)
        {
            WriteInt24(bytes.AsSpan(block * 6), 4194304);
            WriteInt24(bytes.AsSpan(block * 6 + 3), -2097152);
        }

        var converter = new FrameConverter(new WaveFormat(16000, 24, 2), 16000, 0);

        AudioFrame frame = Assert.Single(converter.Convert(bytes, silent: false, arrivedAt: AudioFrame.Length));

        Assert.All(frame.Samples, sample => Assert.Equal(0.125f, sample));
    }

    [Fact]
    public void Convert_1024SamplesArrivingAt5000_StampsFramesBackFromTheArrival()
    {
        var converter = new FrameConverter(new WaveFormat(16000, 16, 1), 16000, 0);

        var frames = converter.Convert(Pcm16(new short[1024]), silent: false, arrivedAt: 5000);

        Assert.Equal(new long[] { 3976, 4488 }, frames.Select(frame => frame.Timestamp));
    }

    [Fact]
    public void Convert_LeftoverSamples_WaitForTheNextCall()
    {
        var converter = new FrameConverter(new WaveFormat(16000, 16, 1), 16000, 0);

        var first = converter.Convert(Pcm16(Ramp(0, 700)), silent: false, arrivedAt: 700);
        var second = converter.Convert(Pcm16(Ramp(700, 324)), silent: false, arrivedAt: 1024);

        AudioFrame onlyFirst = Assert.Single(first);
        AudioFrame frame = Assert.Single(second);
        Assert.Equal(0, onlyFirst.Timestamp);
        Assert.Equal(512, frame.Timestamp);
        for (int i = 0; i < AudioFrame.Length; i++)
        {
            Assert.Equal((512 + i) / 32768f, frame.Samples[i]);
        }
    }

    [Fact]
    public void Convert_Silent_GivesZeroSamplesAndZeroLevel()
    {
        var converter = new FrameConverter(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1), 16000, 0);
        float[] loud = Enumerable.Repeat(0.5f, AudioFrame.Length).ToArray();

        AudioFrame frame = Assert.Single(converter.Convert(Floats(loud), silent: true, arrivedAt: AudioFrame.Length));

        Assert.All(frame.Samples, sample => Assert.Equal(0f, sample));
        Assert.Equal(0f, frame.Level);
    }

    [Fact]
    public void Convert_EmptyBuffer_GivesNoFrames()
    {
        var converter = new FrameConverter(WaveFormat.CreateIeeeFloatWaveFormat(48000, 2), 16000, 0);

        Assert.Empty(converter.Convert(ReadOnlySpan<byte>.Empty, silent: false, arrivedAt: 100));
    }

    [Fact]
    public void Convert_Level_IsTheLoudestMagnitudeIncludingNegativeSamples()
    {
        var converter = new FrameConverter(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1), 16000, 0);
        float[] samples = Enumerable.Repeat(0.1f, AudioFrame.Length).ToArray();
        samples[300] = -0.75f;

        AudioFrame frame = Assert.Single(converter.Convert(Floats(samples), silent: false, arrivedAt: AudioFrame.Length));

        Assert.Equal(0.75f, frame.Level);
    }

    [Fact]
    public void FillSilence_PastTheStart_FillsWholeFramesStampedFromTheStart()
    {
        var converter = new FrameConverter(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1), 16000, 0);

        var frames = converter.FillSilence(1024);

        Assert.Equal(new long[] { 0, 512 }, frames.Select(frame => frame.Timestamp));
        Assert.All(frames.SelectMany(frame => frame.Samples), sample => Assert.Equal(0f, sample));
        Assert.Empty(converter.FillSilence(1000));
    }

    [Fact]
    public void FillSilence_AfterAnHourLongGap_FillsOnlyTheLastSecond()
    {
        var converter = new FrameConverter(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1), 16000, 0);

        var frames = converter.FillSilence(3600L * 16000);

        // A second is 16000 samples: 31 whole frames, with the remaining 128 samples waiting for the next call.
        Assert.Equal(31, frames.Count);
        Assert.Equal(3600L * 16000 - 16000, frames[0].Timestamp);
    }

    [Fact]
    public void FillSilence_BeforeTheNewestSample_GivesNoFrames()
    {
        var converter = new FrameConverter(WaveFormat.CreateIeeeFloatWaveFormat(16000, 1), 16000, 0);
        Assert.Single(converter.Convert(Floats(new float[AudioFrame.Length]), silent: false, arrivedAt: 2000));

        Assert.Empty(converter.FillSilence(1500));
    }

    [Fact]
    public void Constructor_8BitPcm_ThrowsNotSupportedException()
    {
        Assert.Throws<NotSupportedException>(() => new FrameConverter(new WaveFormat(16000, 8, 1), 16000, 0));
    }

    // Interleaved 48 kHz stereo floats: left is 0.6 and right is 0.2 times a 1 kHz sine.
    private static byte[] StereoSine(int frames)
    {
        byte[] bytes = new byte[frames * 8];
        for (int i = 0; i < frames; i++)
        {
            double sine = Math.Sin(2 * Math.PI * 1000 * i / 48000.0);
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 8), (float)(0.6 * sine));
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 8 + 4), (float)(0.2 * sine));
        }

        return bytes;
    }

    private static byte[] Pcm16(short[] values)
    {
        byte[] bytes = new byte[values.Length * 2];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(i * 2), values[i]);
        }

        return bytes;
    }

    private static byte[] Floats(float[] values)
    {
        byte[] bytes = new byte[values.Length * 4];
        for (int i = 0; i < values.Length; i++)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), values[i]);
        }

        return bytes;
    }

    private static void WriteInt24(Span<byte> target, int value)
    {
        target[0] = (byte)value;
        target[1] = (byte)(value >> 8);
        target[2] = (byte)(value >> 16);
    }

    // The values start, start + 1, ... so that each sample's position shows in the output.
    private static short[] Ramp(int start, int count) => Enumerable.Range(start, count).Select(i => (short)i).ToArray();
}
