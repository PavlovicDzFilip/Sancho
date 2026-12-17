using System.Collections.ObjectModel;
using Sancho.Audio;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sancho.UI;

// Chooses the microphone (Me), then the playback device (Others), and saves both. Esc on the first step closes it without saving.
internal sealed class DevicePickerDialog : Dialog
{
    private static readonly StepText MicrophoneText = new(
        "Microphone (Me)", "Enter: choose   Esc: cancel", "The saved microphone isn't connected.", "No recording device found.");

    private static readonly StepText PlaybackText = new(
        "Playback device (Others)", "Enter: choose   Esc: back", "The saved playback device isn't connected.", "No playback device found.");

    private readonly IApplication _app;
    private readonly AudioInputs _audio;
    private readonly Label _heading;
    private readonly ListView _list;
    private readonly Label _note;
    private readonly Label _hint;
    private List<AudioDevice> _devices = [];
    private List<string> _rows = [];
    private string? _microphone;

    public DevicePickerDialog(IApplication app, AudioInputs audio)
    {
        _app = app;
        _audio = audio;
        Title = "Audio devices";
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

        ShowStep(Input.Me, selectedId: null);
    }

    internal Input Step { get; private set; }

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
            Back();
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
        var chosen = SelectedDeviceId();
        if (Step == Input.Me)
        {
            _microphone = chosen;
            ShowStep(Input.Others, selectedId: null);
        }
        else
        {
            _audio.ChooseDevices(_microphone, chosen);
            RequestStop();
        }
    }

    private void Back()
    {
        if (Step == Input.Others)
        {
            ShowStep(Input.Me, selectedId: _microphone);
        }
        else
        {
            RequestStop();
        }
    }

    // Lists the devices of one input. The row for selectedId is selected, else the current device's row, else the first row.
    private void ShowStep(Input step, string? selectedId)
    {
        Step = step;
        var text = step == Input.Me ? MicrophoneText : PlaybackText;
        var current = _audio.DeviceId(step);
        _devices = [.. _audio.Devices(step)];
        _rows = [.. _devices.Select(device => device.Id == current ? $"{device.Name} (current)" : device.Name)];
        _heading.Text = text.Heading;
        _hint.Text = text.Hint;
        _note.Text = NoteFor(text, current);
        _list.SetSource(new ObservableCollection<string>(_rows));
        _list.SelectedItem = RowToSelect(selectedId, current);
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

    private int? RowToSelect(string? selectedId, string? current)
    {
        if (_devices.Count == 0)
        {
            return null;
        }

        return IndexOf(selectedId) ?? IndexOf(current) ?? 0;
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
