using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using NAudio.Wave;

namespace Sancho.Console.Audio;

/// <summary>
/// Captures audio from a microphone device using NAudio (Windows only) and
/// writes it as 16-bit PCM chunks at 24000 Hz into a channel. The writer is
/// completed when capture ends, signalling downstream consumers to finalize.
/// </summary>
public sealed class MicrophoneAudioSource : IAudioSource, IDisposable
{
    private readonly int _deviceNumber;
    private readonly string _deviceName;
    private const int SampleRate = 24000;
    private readonly ILogger<MicrophoneAudioSource> _logger;
    private readonly IAudioStatusSink _status;
    private WaveInEvent? _waveIn;

    public MicrophoneAudioSource(int deviceNumber, string deviceName,
        ILogger<MicrophoneAudioSource> logger, IAudioStatusSink status)
    {
        _deviceNumber = deviceNumber;
        _deviceName = deviceName;
        _logger = logger;
        _status = status;
    }

    /// <inheritdoc />
    public async Task CaptureAsync(ChannelWriter<byte[]> writer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);
        cancellationToken.ThrowIfCancellationRequested();

        var format = new WaveFormat(SampleRate, 16, 1); // 16-bit PCM, mono
        var tcs = new TaskCompletionSource();

        _waveIn = new WaveInEvent
        {
            DeviceNumber = _deviceNumber,
            WaveFormat = format,
            BufferMilliseconds = 100 // balance between latency and event frequency
        };

        _logger.LogDebug("Starting capture: {SampleRate} Hz, {Bits}-bit, {Channels} ch, buffer {BufferMs} ms",
            format.SampleRate, format.BitsPerSample, format.Channels, _waveIn.BufferMilliseconds);

        _status.Write($"🎤 Using device [{_deviceNumber}]: {_deviceName}");

        // NAudio fires DataAvailable on a background thread. The buffer
        // is reused between callbacks, so we copy before writing.
        _waveIn.DataAvailable += (_, e) =>
        {
            if (e.BytesRecorded <= 0)
                return;

            var chunk = new byte[e.BytesRecorded];
            Array.Copy(e.Buffer, chunk, e.BytesRecorded);

            // TryWrite returns false if the channel is full (bounded) or
            // completed — skip the chunk to avoid blocking the capture thread.
            if (!writer.TryWrite(chunk))
                _logger.LogWarning("Dropped {Bytes} bytes — channel is full or completed", e.BytesRecorded);
        };

        _waveIn.RecordingStopped += (_, e) =>
        {
            if (e.Exception is not null)
                _logger.LogError(e.Exception, "Recording stopped with error");
            else
                _logger.LogDebug("Recording stopped");

            // Complete the channel so downstream consumers (e.g. the recorder)
            // finalize; the task itself reports errors only via the log.
            writer.TryComplete();
            if (e.Exception is not null) tcs.TrySetException(e.Exception);
            else tcs.TrySetResult();
        };

        // Stop recording when cancellation is requested
        try
        {
            _waveIn.StartRecording();
            using var registration = cancellationToken.Register(() =>
            {
                _logger.LogDebug("Cancellation requested — stopping recording");
                try { _waveIn?.StopRecording(); }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
            });
            await tcs.Task;
        }
        finally
        {
            writer.TryComplete();
        }
    }

    /// <summary>
    /// Disposes the underlying NAudio device handle.
    /// </summary>
    public void Dispose()
    {
        _waveIn?.Dispose();
        _waveIn = null;
    }
}
