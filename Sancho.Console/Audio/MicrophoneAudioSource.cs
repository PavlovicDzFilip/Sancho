using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using NAudio.Wave;

namespace Sancho.Console.Audio;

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


    public Task CaptureAsync(ChannelWriter<byte[]> writer, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(writer);

        var format = new WaveFormat(SampleRate, 16, 1);
        var tcs = new TaskCompletionSource();

        _waveIn = new WaveInEvent
        {
            DeviceNumber = _deviceNumber,
            WaveFormat = format,
            BufferMilliseconds = 100
        };

        _logger.LogDebug("Starting capture: {SampleRate} Hz, {Bits}-bit, {Channels} ch, buffer {BufferMs} ms",
            format.SampleRate, format.BitsPerSample, format.Channels, _waveIn.BufferMilliseconds);


        _waveIn.DataAvailable += (_, e) =>
        {
            if (e.BytesRecorded <= 0)
                return;

            var chunk = new byte[e.BytesRecorded];
            Array.Copy(e.Buffer, chunk, e.BytesRecorded);


            if (!writer.TryWrite(chunk))
                _logger.LogWarning("Dropped {Bytes} bytes — channel is full or completed", e.BytesRecorded);
        };

        _waveIn.RecordingStopped += (_, e) =>
        {
            if (e.Exception is not null)
                _logger.LogError(e.Exception, "Recording stopped with error");
            else
                _logger.LogDebug("Recording stopped");


            _status.SetMicrophone(null);
            writer.TryComplete();
            tcs.TrySetResult();
        };


        cancellationToken.Register(() =>
        {
            _logger.LogDebug("Cancellation requested — stopping recording");
            try
            {
                _waveIn?.StopRecording();
            }
            catch
            {
            }
        });

        _waveIn.StartRecording();
        _status.SetMicrophone(_deviceName);
        return tcs.Task;
    }


    public void Dispose()
    {
        _waveIn?.Dispose();
        _waveIn = null;
    }
}