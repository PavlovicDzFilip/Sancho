using Microsoft.Extensions.Logging;
using NAudio.Wave;
using Sancho.Console.Audio.Linux;
using Sancho.Console.Audio.Unix;
using Sancho.Console.Audio.Windows;
using Spectre.Console;

namespace Sancho.Console.Audio;

public class AudioSourceFactory(
    ILoggerFactory loggerFactory)
{
    public virtual IAudioSource Create()
        => CreatePlatformSource();

    internal virtual IAudioSource CreateCapture() => Create();

    private IAudioSource CreatePlatformSource()
    {
        if (OperatingSystem.IsWindows())
            return CreateWindowsSource();
        if (OperatingSystem.IsMacOS())
            return CreateMacOsSource();
        if (OperatingSystem.IsLinux())
            return CreateLinuxSource();

        throw new PlatformNotSupportedException("Audio capture is not supported on this platform.");
    }


    public virtual IAudioSource CreateLoopback()
        => CreatePlatformLoopback();

    internal virtual IAudioSource CreateLoopbackCapture() => CreateLoopback();

    private IAudioSource CreatePlatformLoopback()
    {
        if (OperatingSystem.IsWindows())
            return new LoopbackAudioSource(
                loggerFactory.CreateLogger<LoopbackAudioSource>());

        if (OperatingSystem.IsLinux())
        {
            var monitor = LinuxLoopbackDevices.ResolveDefaultSinkMonitor();
            return new FfmpegAudioSource($"System output: {monitor}",
                ["-f", "pulse", "-i", monitor], fallbackInputArgs: null,
                loggerFactory.CreateLogger<FfmpegAudioSource>());
        }

        throw new PlatformNotSupportedException(
            "Meeting mode system audio capture is supported on Windows and Linux; macOS requires a virtual audio device and is not supported yet.");
    }

    private MicrophoneAudioSource CreateWindowsSource()
    {
        var count = WaveInEvent.DeviceCount;

        if (count == 0)
            throw new InvalidOperationException(
                "No recording devices found. Plug in a microphone and try again.");

        int selected;

        if (count == 1)
        {
            selected = 0;
        }
        else
        {
            var choices = Enumerable.Range(0, count)
                .Select(i => WaveInEvent.GetCapabilities(i).ProductName)
                .ToList();

            var prompt = new SelectionPrompt<int>()
                .Title("🎤 Multiple microphones found. Select one:")
                .AddChoices(choices.Select((_, i) => i));

            prompt.UseConverter(i => Markup.Escape(choices[i]));

            selected = AnsiConsole.Prompt(prompt);
        }

        var deviceName = WaveInEvent.GetCapabilities(selected).ProductName;

        return new MicrophoneAudioSource(selected, deviceName,
            loggerFactory.CreateLogger<MicrophoneAudioSource>());
    }

    private FfmpegAudioSource CreateMacOsSource()
    {
        var devices = MacOs.FfmpegDevices.ListAvFoundationAudioDevices();
        var device = PickDevice(devices);
        return new FfmpegAudioSource(
            device.Name,
            ["-f", "avfoundation", "-i", $":{device.Index}"],
            fallbackInputArgs: null,
            loggerFactory.CreateLogger<FfmpegAudioSource>());
    }

    private FfmpegAudioSource CreateLinuxSource()
    {
        var choice = LinuxAudioDevices.SelectMicrophone(LinuxAudioDevices.Discover(), devices =>
        {
            var prompt = new SelectionPrompt<int>()
                .Title("🎤 Multiple microphones found. Select one:")
                .AddChoices(Enumerable.Range(0, devices.Count));
            prompt.UseConverter(index => Markup.Escape($"{devices[index].Description} ({devices[index].Name})"));
            return AnsiConsole.Prompt(prompt);
        });
        return new FfmpegAudioSource(
            choice.Description, choice.InputArguments, choice.FallbackArguments,
            loggerFactory.CreateLogger<FfmpegAudioSource>());
    }

    private static MacOs.FfmpegDevices.Device PickDevice(IReadOnlyList<MacOs.FfmpegDevices.Device> devices)
    {
        if (devices.Count == 0)
            throw new InvalidOperationException(
                "No recording devices found. Plug in a microphone and try again.");

        if (devices.Count == 1)
            return devices[0];

        var prompt = new SelectionPrompt<int>()
            .Title("🎤 Multiple microphones found. Select one:")
            .AddChoices(devices.Select((_, i) => i));

        prompt.UseConverter(i => Markup.Escape(devices[i].Name));

        return devices[AnsiConsole.Prompt(prompt)];
    }
}
