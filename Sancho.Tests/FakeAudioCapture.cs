using Sancho.Audio;

namespace Sancho.Tests;

// A capture the tests drive by hand: they plug devices in and out, and emit frames.
internal sealed class FakeAudioCapture(Input input, params AudioDevice[] devices) : IAudioCapture
{
    public const string MicrophoneId = "mic-1";
    public const string PlaybackId = "speakers-1";

    public List<AudioDevice> Devices { get; } = [.. devices];

    // The Windows default device for this input's flow, which a test can change by hand.
    public string? DefaultDevice { get; set; } = devices.Length > 0 ? devices[0].Id : null;

    public string? RunningDeviceId { get; private set; }

    public int StartCount { get; private set; }

    public bool FailToStart { get; set; }

    public Input Input => input;

    public event Action<AudioFrame>? FrameCaptured;

    public event Action? Lost;

    public event Action? DevicesChanged;

    public IReadOnlyList<AudioDevice> ListDevices() => [.. Devices];

    public string? DefaultDeviceId() => DefaultDevice;

    // Simulates Windows changing the default device, which raises DevicesChanged as the real capture does.
    public void ChangeDefault(string? deviceId)
    {
        DefaultDevice = deviceId;
        DevicesChanged?.Invoke();
    }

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
