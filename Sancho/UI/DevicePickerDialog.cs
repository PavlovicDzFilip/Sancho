using System.Collections.ObjectModel;
using Sancho.Audio;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sancho.UI;

// Chooses the microphone (Me) and saves it. Esc closes it without saving.
internal sealed class DevicePickerDialog : Dialog
{
    private static readonly StepText MicrophoneText = new(
        "Microphone (Me)", "Enter: choose   Esc: cancel", "The saved microphone isn't connected.", "No recording device found.");

    private readonly IApplication _app;
    private readonly AudioInputs _audio;
    private readonly Label _heading;
    private readonly ListView _list;
    private readonly Label _note;
    private readonly Label _hint;
    private List<AudioDevice> _devices = [];
    private List<string> _rows = [];

    public DevicePickerDialog(IApplication app, AudioInputs audio)
    {
        _app = app;
        _audio = audio;
        Title = "Microphone";
        Width = Dim.Percent(80);
        Height = Dim.Percent(60);

        _heading = Line(0);
        _list = new ListView { X = 0, Y = 1, Width = Dim.Fill(), Height = Dim.Fill(2), CanFocus = false };
        _note = Line(Pos.AnchorEnd(2));
        _hint = Line(Pos.AnchorEnd(1));
        Add(_heading, _list, _note, _hint);

        _list.Accepting += (_, e) =>
        {
            e.Handled = true;
            Choose();
        };
        _app.Keyboard.KeyDown += OnKeyDown;

        ShowMicrophone();
    }

    internal IReadOnlyList<string> Rows => _rows;

    internal string Note => _note.Text;

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _app.Keyboard.KeyDown -= OnKeyDown;
        }

        base.Dispose(disposing);
    }

    private void OnKeyDown(object? sender, Key key)
    {
        if (key.Handled || !ReferenceEquals(_app.TopRunnableView, this))
        {
            return;
        }

        var handled = true;
        if (key == Key.Enter)
        {
            Choose();
        }
        else if (key == Key.Esc)
        {
            RequestStop();
        }
        else if (key == Key.CursorUp)
        {
            _list.MoveUp(false);
        }
        else if (key == Key.CursorDown)
        {
            _list.MoveDown(false);
        }
        else if (key == Key.PageUp)
        {
            _list.MovePageUp(false);
        }
        else if (key == Key.PageDown)
        {
            _list.MovePageDown(false);
        }
        else
        {
            handled = false;
        }

        key.Handled = handled;
    }

    private void Choose()
    {
        _audio.ChooseMicrophone(SelectedDeviceId());
        RequestStop();
    }

    // Lists the recording devices. The current microphone's row is selected, else the first row.
    private void ShowMicrophone()
    {
        var current = _audio.DeviceId(Input.Me);
        _devices = [.. _audio.Devices(Input.Me)];
        _rows = [.. _devices.Select(device => device.Id == current ? $"{device.Name} (current)" : device.Name)];
        _heading.Text = MicrophoneText.Heading;
        _hint.Text = MicrophoneText.Hint;
        _note.Text = NoteFor(MicrophoneText, current);
        _list.SetSource(new ObservableCollection<string>(_rows));
        _list.SelectedItem = RowToSelect(current);
    }

    // With no devices at all, that is what the note says, even when a device was saved.
    private string NoteFor(StepText text, string? current)
    {
        if (_devices.Count == 0)
        {
            return text.NoDevice;
        }

        return current is not null && IndexOf(current) is null ? text.Missing : string.Empty;
    }

    private int? RowToSelect(string? current)
    {
        if (_devices.Count == 0)
        {
            return null;
        }

        return IndexOf(current) ?? 0;
    }

    private string? SelectedDeviceId() => _list.SelectedItem is { } index && index < _devices.Count ? _devices[index].Id : null;

    private int? IndexOf(string? deviceId)
    {
        var index = _devices.FindIndex(device => device.Id == deviceId);
        return index < 0 ? null : index;
    }

    // A label that cuts long text at its edge. Word wrap would move a long device name onto a row that isn't shown.
    private static Label Line(Pos y)
    {
        var label = new Label { X = 0, Y = y, Width = Dim.Fill() };
        label.TextFormatter.WordWrap = false;
        return label;
    }

    private sealed record StepText(string Heading, string Hint, string Missing, string NoDevice);
}
