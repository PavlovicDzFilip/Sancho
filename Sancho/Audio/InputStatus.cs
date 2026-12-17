namespace Sancho.Audio;

// Off: no available Agent hears the input. NoDevice: one does, but no device is chosen. Lost: the chosen device is missing or wouldn't start.
internal enum InputStatus
{
    Off,
    NoDevice,
    Lost,
    Capturing,
}
