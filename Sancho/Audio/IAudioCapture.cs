namespace Sancho.Audio;

// Captures one input: Me from a recording device, Others from what a playback device plays. The WASAPI adapters and the tests' fake
// implement it.
internal interface IAudioCapture : IDisposable
{
    Input Input { get; }

    // Raised for every frame, on the capture's own thread. Handlers must return quickly and must not call Start or Stop.
    event Action<AudioFrame>? FrameCaptured;

    // Raised, on any thread, when capture stops without Stop being called, for example when the device is unplugged.
    event Action? Lost;

    // Raised, on any thread, when a device is added, removed, enabled, disabled, plugged in or unplugged.
    event Action? DevicesChanged;

    // The devices this input can use now: the present and enabled recording devices for Me, playback devices for Others.
    IReadOnlyList<AudioDevice> ListDevices();

    // The Windows default device for this input's flow — the default recording device for Me and the default playback device
    // (Multimedia role) for Others — or null when there is none. AudioInputs uses it for Others.
    string? DefaultDeviceId();

    // Starts capturing from the device, stopping any capture already running. Throws when the device can't be opened.
    void Start(string deviceId);

    // Stops capturing, without raising Lost. Does nothing when nothing is being captured.
    void Stop();
}
