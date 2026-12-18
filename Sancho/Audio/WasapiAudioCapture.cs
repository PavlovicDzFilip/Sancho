using System.Runtime.Versioning;
using Microsoft.Extensions.Logging;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace Sancho.Audio;

// Captures one input with NAudio's WASAPI recorder and frames the audio with FrameConverter. The subclasses choose the flow and loopback.
[SupportedOSPlatform("windows")]
internal abstract class WasapiAudioCapture : IAudioCapture
{
    private static readonly TimeSpan SilencePeriod = TimeSpan.FromMilliseconds(100);

    // Filled silence stops this far behind now, so it never overlaps data that is still on its way.
    private static readonly TimeSpan SilenceMargin = TimeSpan.FromMilliseconds(200);

    private readonly DataFlow _flow;
    private readonly bool _loopback;
    private readonly TimeProvider _time;
    private readonly ILogger _logger;
    private readonly MMDeviceEnumerator _enumerator;
    private readonly MMDeviceNotificationClient _notifications;
    private readonly Lock _gate = new();
    private WasapiRecorder? _recorder;
    private FrameConverter? _converter;
    private ITimer? _silenceTimer;

    protected WasapiAudioCapture(Input input, DataFlow flow, bool loopback, TimeProvider time, ILogger logger)
    {
        Input = input;
        _flow = flow;
        _loopback = loopback;
        _time = time;
        _logger = logger;
        _enumerator = new MMDeviceEnumerator();
        _notifications = _enumerator.CreateNotificationClient(useSynchronizationContext: false);
        _notifications.DeviceStateChanged += (_, _) => DevicesChanged?.Invoke();
        _notifications.DeviceAdded += (_, _) => DevicesChanged?.Invoke();
        _notifications.DeviceRemoved += (_, _) => DevicesChanged?.Invoke();
        _notifications.DefaultDeviceChanged += (_, e) =>
        {
            if (e.Flow == _flow && e.Role == Role.Multimedia)
            {
                DevicesChanged?.Invoke();
            }
        };
    }

    public Input Input { get; }

    public event Action<AudioFrame>? FrameCaptured;

    public event Action? Lost;

    public event Action? DevicesChanged;

    public IReadOnlyList<AudioDevice> ListDevices()
    {
        using MMDeviceCollection devices = _enumerator.EnumerateAudioEndPoints(_flow, DeviceState.Active);
        var result = new List<AudioDevice>(devices.Count);
        foreach (MMDevice device in devices)
        {
            using (device)
            {
                result.Add(new AudioDevice(device.ID, device.FriendlyName));
            }
        }

        return result;
    }

    public string? DefaultDeviceId()
    {
        if (!_enumerator.TryGetDefaultAudioEndpoint(_flow, Role.Multimedia, out MMDevice? device))
        {
            return null;
        }

        using (device)
        {
            return device.ID;
        }
    }

    public void Start(string deviceId)
    {
        Stop();

        // The recorder uses its device only while it starts, so the device can be disposed when Start returns.
        using MMDevice device = _enumerator.GetDevice(deviceId);
        if (device.State != DeviceState.Active)
        {
            throw new InvalidOperationException($"{device.FriendlyName} isn't available.");
        }

        var builder = new WasapiRecorderBuilder().WithDevice(device);
        if (_loopback)
        {
            builder = builder.WithLoopbackCapture();
        }

        WasapiRecorder recorder = builder.Build();
        recorder.DataAvailable += (buffer, flags, _, _) => OnDataAvailable(recorder, buffer, flags);
        recorder.RecordingStopped += (_, e) => OnRecordingStopped(recorder, e);
        lock (_gate)
        {
            _recorder = recorder;
        }

        try
        {
            recorder.StartRecording();
            lock (_gate)
            {
                // The recorder can already have stopped with an error, which clears _recorder.
                if (_recorder == recorder)
                {
                    _converter = new FrameConverter(recorder.WaveFormat, _time.TimestampFrequency, _time.GetTimestamp());
                    _silenceTimer = _time.CreateTimer(OnSilenceTimer, null, SilencePeriod, SilencePeriod);
                }
            }
        }
        catch
        {
            Stop();
            throw;
        }

        _logger.LogInformation("{Input} is capturing from {Device} as {Format}", Input, device.FriendlyName, recorder.WaveFormat);
    }

    public void Stop()
    {
        WasapiRecorder? recorder;
        ITimer? timer;
        lock (_gate)
        {
            recorder = _recorder;
            timer = _silenceTimer;
            _recorder = null;
            _converter = null;
            _silenceTimer = null;
        }

        timer?.Dispose();
        if (recorder is not null)
        {
            recorder.StopRecording();
            recorder.Dispose();
        }
    }

    public void Dispose()
    {
        Stop();
        _notifications.Dispose();
        _enumerator.Dispose();
    }

    private void OnDataAvailable(WasapiRecorder source, ReadOnlySpan<byte> buffer, AudioClientBufferFlags flags)
    {
        if (buffer.IsEmpty)
        {
            return;
        }

        bool silent = (flags & AudioClientBufferFlags.Silent) != 0;
        lock (_gate)
        {
            FrameConverter? converter = _converter;
            if (source != _recorder || converter is null)
            {
                return;
            }

            foreach (AudioFrame frame in converter.Convert(buffer, silent, _time.GetTimestamp()))
            {
                FrameCaptured?.Invoke(frame);
            }
        }
    }

    private void OnSilenceTimer(object? state)
    {
        lock (_gate)
        {
            FrameConverter? converter = _converter;
            if (converter is null)
            {
                return;
            }

            long until = _time.GetTimestamp() - SilenceMargin.Ticks * _time.TimestampFrequency / TimeSpan.TicksPerSecond;
            foreach (AudioFrame frame in converter.FillSilence(until))
            {
                FrameCaptured?.Invoke(frame);
            }
        }
    }

    private void OnRecordingStopped(WasapiRecorder source, StoppedEventArgs e)
    {
        lock (_gate)
        {
            if (source != _recorder)
            {
                return;
            }

            _recorder = null;
            _converter = null;
            _silenceTimer?.Dispose();
            _silenceTimer = null;
        }

        _logger.LogWarning(e.Exception, "{Input} capture stopped", Input);
        Task.Run(source.Dispose);
        Lost?.Invoke();
    }
}
