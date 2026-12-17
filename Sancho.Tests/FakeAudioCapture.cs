using Sancho.Audio;

namespace Sancho.Tests;

// A capture the tests drive by hand: they plug devices in and out, and emit frames.
internal sealed class FakeAudioCapture(Input input, params AudioDevice[] devices) : IAudioCapture
{
    public const string MicrophoneId = "mic-1";
    public const string PlaybackId = "speakers-1";

    public List<AudioDevice> Devices { get; } = [.. devices];

    public string? RunningDeviceId { get; private set; }

    public int StartCount { get; private set; }

    public bool FailToStart { get; set; }

    public Input Input => input;

    public event Action<AudioFrame>? FrameCaptured;

    public event Action? Lost;

    public event Action? DevicesChanged;

    public IReadOnlyList<AudioDevice> ListDevices() => [.. Devices];

    public void Start(string deviceId)
    {
        StartCount++;
        RunningDeviceId = null;
        if (FailToStart || Devices.All(device => device.Id != deviceId))
        {
            throw new InvalidOperationException($"{deviceId} can't be opened.");
        }

        RunningDeviceId = deviceId;
    }

    public void Stop() => RunningDeviceId = null;

    public void Emit(AudioFrame frame) => FrameCaptured?.Invoke(frame);

    public void Unplug(string deviceId)
    {
        Devices.RemoveAll(device => device.Id == deviceId);
        if (RunningDeviceId == deviceId)
        {
            RunningDeviceId = null;
            Lost?.Invoke();
        }

        DevicesChanged?.Invoke();
    }

    public void PlugIn(AudioDevice device)
    {
        Devices.Add(device);
        DevicesChanged?.Invoke();
    }

    public void Dispose()
    {
    }
}
