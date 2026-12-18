using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Agents;
using Sancho.Audio;
using Sancho.Shell;
using Sancho.Storage;
using Sancho.UI;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Time;
using Terminal.Gui.Views;

namespace Sancho.Tests;

public class DevicePickerDialogTests
{
    private const string SecondMicrophone = "mic-2";

    private static readonly AudioDevice[] Microphones =
    [
        new(FakeAudioCapture.MicrophoneId, "Microphone"),
        new(SecondMicrophone, "Second microphone"),
    ];

    [Fact]
    public void Rows_SavedMicrophone_IsMarkedCurrentAndSelected()
    {
        using var temporary = new TemporaryDirectory();
        var audio = NewAudio(temporary, new AppConfig(SecondMicrophone, null), Microphones);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new DevicePickerDialog(app, audio);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        Assert.Equal(new[] { "Microphone", "Second microphone (current)" }, dialog.Rows);
        Assert.Equal(1, SelectedRow(dialog));

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_Enter_SavesTheChosenMicrophone()
    {
        using var temporary = new TemporaryDirectory();
        var audio = NewAudio(temporary, new AppConfig(FakeAudioCapture.MicrophoneId, null), Microphones);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new DevicePickerDialog(app, audio);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);

        Assert.True(dialog.StopRequested);
        var saved = AppConfig.Load(HomeIn(temporary));
        Assert.Equal(SecondMicrophone, saved.Microphone);
        Assert.Null(saved.SpeechModel);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_Esc_ClosesAndLeavesConfigAsItWas()
    {
        using var temporary = new TemporaryDirectory();
        var audio = NewAudio(temporary, new AppConfig(FakeAudioCapture.MicrophoneId, null), Microphones);
        var before = File.ReadAllText(HomeIn(temporary).ConfigFile);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new DevicePickerDialog(app, audio);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);
        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);

        app.Keyboard.RaiseKeyDownEvent(Key.Esc);

        Assert.True(dialog.StopRequested);
        Assert.Equal(before, File.ReadAllText(HomeIn(temporary).ConfigFile));

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Note_SavedMicrophoneNotListed_SaysSoAndSelectsTheFirstRow()
    {
        using var temporary = new TemporaryDirectory();
        var audio = NewAudio(temporary, new AppConfig("mic-gone", null), Microphones);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new DevicePickerDialog(app, audio);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        Assert.Equal("The saved microphone isn't connected.", dialog.Note);
        Assert.Equal(new[] { "Microphone", "Second microphone" }, dialog.Rows);
        Assert.Equal(0, SelectedRow(dialog));

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_EnterWithNoRecordingDevices_ClosesAndSavesNoMicrophone()
    {
        using var temporary = new TemporaryDirectory();
        var audio = NewAudio(temporary, new AppConfig(FakeAudioCapture.MicrophoneId, null), []);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new DevicePickerDialog(app, audio);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        Assert.Equal("No recording device found.", dialog.Note);
        Assert.Empty(dialog.Rows);
        Assert.Null(SelectedRow(dialog));

        app.Keyboard.RaiseKeyDownEvent(Key.Enter);

        Assert.True(dialog.StopRequested);
        var saved = AppConfig.Load(HomeIn(temporary));
        Assert.Null(saved.Microphone);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    private static int? SelectedRow(DevicePickerDialog dialog) => dialog.SubViews.OfType<ListView>().Single().SelectedItem;

    private static SanchoHome HomeIn(TemporaryDirectory temporary) => new(Path.Combine(temporary.Path, "home"));

    // Saves the config, then gives an AudioInputs that has loaded it. Its AgentList is empty, and nothing starts.
    private static AudioInputs NewAudio(TemporaryDirectory temporary, AppConfig saved, AudioDevice[] microphones)
    {
        var home = HomeIn(temporary);
        saved.Save(home);
        var agents = new AgentList(
            new AgentStore(home), home, [], new ShellCommandRunner(NullLogger<ShellCommandRunner>.Instance),
            new InlineMainThread(), TimeProvider.System, NullLogger<AgentList>.Instance);
        var audio = new AudioInputs(
            [new FakeAudioCapture(Input.Me, microphones), new FakeAudioCapture(Input.Others)],
            home, agents, new InlineMainThread(), TimeProvider.System, NullLogger<AudioInputs>.Instance);
        audio.Load();
        return audio;
    }
}
