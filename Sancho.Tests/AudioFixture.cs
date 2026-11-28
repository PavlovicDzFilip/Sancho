using System.Diagnostics;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Loads the recorded audio fixtures and prepares them for the decode pipeline.
/// Moved verbatim from <see cref="DecodeTests"/> so the hallucination-guard and
/// end-to-end fixtures share one loader.
/// </summary>
internal static class AudioFixture
{
    /// <summary>Feeds PCM16 bytes in 100 ms chunks, matching the capture cadence.</summary>
    public static async IAsyncEnumerable<byte[]> Chunked(byte[] pcm, int ChunkSamples)
    {
        for (var i = 0; i < pcm.Length; i += ChunkSamples * 2)
        {
            var count = Math.Min(ChunkSamples * 2, pcm.Length - i);
            yield return pcm.AsSpan(i, count).ToArray();
        }

        await Task.CompletedTask;
    }

    /// <summary>Decodes any ffmpeg-readable audio file to 24 kHz mono PCM16.</summary>
    public static async Task<byte[]> LoadWithFfmpegAsync(string path, CancellationToken ct)
    {
        var start = new ProcessStartInfo("ffmpeg")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        foreach (var argument in new[] { "-v", "error", "-i", path, "-f", "s16le", "-ar", "24000", "-ac", "1", "pipe:1" })
            start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start ffmpeg.");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var output = new MemoryStream();
        try
        {
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.StandardOutput.BaseStream.CopyToAsync(output, timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            Assert.True(process.ExitCode == 0, $"ffmpeg failed: {await error}");
            Assert.True(output.Length > 0 && output.Length % 2 == 0, "Expected whole PCM16 samples.");
            return output.ToArray();
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
        }
    }

    /// <summary>Converts any Media Foundation-readable audio file (wav, m4a, mp3, ...) to 24 kHz mono PCM16.</summary>
    public static byte[] LoadAs24kMonoPcm16(string path)
    {
        using var audio = new MediaFoundationReader(path);
        var channels = audio.WaveFormat.Channels;
        var resampler = new WdlResamplingSampleProvider(audio.ToSampleProvider(), 24000);

        var floats = new List<float>();
        var buffer = new float[4096];
        int read;
        while ((read = resampler.Read(buffer, 0, buffer.Length)) > 0)
            floats.AddRange(buffer.AsSpan(0, read).ToArray());

        var mono = new float[floats.Count / channels];
        for (var i = 0; i < mono.Length; i++)
        {
            var sum = 0f;
            for (var c = 0; c < channels; c++)
                sum += floats[i * channels + c];
            mono[i] = sum / channels;
        }

        var pcm = new byte[mono.Length * 2];
        for (var i = 0; i < mono.Length; i++)
        {
            var s = (short)(Math.Clamp(mono[i], -1f, 1f) * short.MaxValue);
            pcm[i * 2] = (byte)(s & 0xFF);
            pcm[i * 2 + 1] = (byte)((s >> 8) & 0xFF);
        }

        return pcm;
    }

    /// <summary>
    /// Loads a fixture as 24 kHz mono PCM16 on every supported OS: Media
    /// Foundation on Windows, ffmpeg elsewhere (the same branch the existing
    /// end-to-end decode test uses).
    /// </summary>
    public static async Task<byte[]> LoadAs24kMonoPcm16Async(string path, CancellationToken ct)
        => OperatingSystem.IsWindows()
            ? LoadAs24kMonoPcm16(path)
            : await LoadWithFfmpegAsync(path, ct);

    /// <summary>
    /// Linear gain to <paramref name="targetDbfs"/> RMS, computed from the
    /// samples. If the gain would push the peak above full scale it is capped
    /// at <c>1/peak</c> so nothing clips. All-zero input is returned unchanged.
    /// Test-only: the product pipeline never normalizes.
    /// </summary>
    public static float[] NormalizeToRms(float[] samples, double targetDbfs = -20.0)
    {
        double sumSquares = 0;
        var peak = 0f;
        foreach (var sample in samples)
        {
            sumSquares += sample * (double)sample;
            var magnitude = Math.Abs(sample);
            if (magnitude > peak)
                peak = magnitude;
        }

        if (samples.Length == 0 || sumSquares <= double.Epsilon || peak <= 0)
            return samples;

        var rms = Math.Sqrt(sumSquares / samples.Length);
        var gain = Math.Pow(10, (targetDbfs - 20 * Math.Log10(rms)) / 20.0);
        var maxGain = 1.0 / peak;
        if (gain > maxGain)
            gain = maxGain;

        var result = new float[samples.Length];
        for (var i = 0; i < samples.Length; i++)
            result[i] = (float)(samples[i] * gain);
        return result;
    }
}
