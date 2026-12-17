namespace Sancho.Audio;

// A recording or playback device. Id is the Windows endpoint ID that config.json saves.
internal sealed record AudioDevice(string Id, string Name);
