using System.Collections.ObjectModel;
using System.Diagnostics.CodeAnalysis;
using System.Security;
using Sancho.Agents;
using Sancho.Providers;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Sancho.UI;

internal sealed class NewAgentDialog : Dialog
{
    private readonly IApplication _app;
    private readonly AgentList _agents;
    private readonly IReadOnlyList<IProvider> _installedProviders;
    private readonly bool _providerSkipped;
    private readonly Label _heading;
    private readonly TextField _filter;
    private readonly ListView _list;
    private readonly Label _error;
    private readonly Label _note;
    private readonly Label _hint;
    private string _folder;
    private List<Row> _rows = [];
    private List<(string Name, string FullPath)> _subfolders = [];
    private int _providerIndex;

    public NewAgentDialog(IApplication app, AgentList agents, IReadOnlyList<IProvider> installedProviders, string startDirectory)
    {
        _app = app;
        _agents = agents;
        _installedProviders = installedProviders;
        _providerSkipped = installedProviders.Count == 1;
        _folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(startDirectory));

        Title = "New agent";
        Width = Dim.Percent(80);
        Height = Dim.Percent(80);

        _heading = Line(0);
        _filter = new TextField { X = 0, Y = 1, Width = Dim.Fill() };
        _list = new ListView { X = 0, Y = 2, Width = Dim.Fill(), Height = Dim.Fill(3), CanFocus = false };
        _error = Line(Pos.AnchorEnd(3));
        _error.SetScheme(new Scheme(new Attribute(new Color(ColorName16.Red), Color.None)));
        _note = Line(Pos.AnchorEnd(2));
        _hint = Line(Pos.AnchorEnd(1));
        Add(_heading, _filter, _list, _error, _note, _hint);

        _list.Accepting += (_, e) =>
        {
            e.Handled = true;
            Choose();
        };
        _filter.ValueChanged += OnFilterChanged;
        _app.Keyboard.KeyDown += OnKeyDown;
        _app.Paste += OnPaste;

        if (_providerSkipped)
        {
            ShowDirectoryStep();
        }
        else
        {
            ShowProviderStep();
        }
    }

    internal NewAgentStep Step { get; private set; }

    internal string CurrentDirectory => _folder;

    internal IReadOnlyList<string> Rows => [.. _rows.Select(row => row.Label)];

    private IProvider ChosenProvider => _installedProviders[_providerIndex];

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _app.Keyboard.KeyDown -= OnKeyDown;
            _app.Paste -= OnPaste;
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
            if (Step == NewAgentStep.Directory && TryFullPath(_filter.Text, out var typed))
            {
                Open(typed);
            }
            else
            {
                Choose();
            }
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
        else if (key == Key.CursorRight && Step == NewAgentStep.Directory)
        {
            if (_list.SelectedItem is { } index && _rows[index] is { Path: { } path, IsParent: false })
            {
                Open(path);
            }
        }
        else if (key == Key.CursorLeft && Step == NewAgentStep.Directory)
        {
            if (Path.GetDirectoryName(_folder) is { } parent)
            {
                Open(parent);
            }
        }
        else
        {
            handled = false;
        }

        key.Handled = handled;
    }

    private void OnFilterChanged(object? sender, ValueChangedEventArgs<string?> e)
    {
        ShowFolderRows(e.NewValue ?? string.Empty);
    }

    private void OnPaste(object? sender, PasteEventArgs e)
    {
        // Caught here, not in ValueChanged: typing fires that on every key, so C:\ would open as soon as its backslash is typed.
        if (e.Handled || Step != NewAgentStep.Directory || !ReferenceEquals(_app.TopRunnableView, this) || !TryFullPath(e.Text, out var folder))
        {
            return;
        }

        e.Handled = true;
        Open(folder);
    }

    private void Choose()
    {
        if (_list.SelectedItem is not { } index)
        {
            return;
        }

        switch (Step)
        {
            case NewAgentStep.Provider:
                _providerIndex = index;
                ShowDirectoryStep();
                break;
            case NewAgentStep.Directory:
                if (_rows[index].Path is { } path)
                {
                    Open(path);
                }
                else
                {
                    ShowPermissionsStep();
                }

                break;
            case NewAgentStep.Permissions:
                _agents.Create(ChosenProvider, _folder, ChosenProvider.PermissionOptions[index]);
                RequestStop();
                break;
        }
    }

    private void Back()
    {
        switch (Step)
        {
            case NewAgentStep.Permissions:
                ShowDirectoryStep();
                break;
            case NewAgentStep.Directory when !_providerSkipped:
                ShowProviderStep();
                break;
            default:
                RequestStop();
                break;
        }
    }

    private void ShowProviderStep()
    {
        Step = NewAgentStep.Provider;
        var hasProviders = _installedProviders.Count > 0;
        _heading.Text = hasProviders ? "Provider" : "No Provider is installed.";
        _note.Text = hasProviders ? string.Empty : "Install Claude Code, Codex or Cursor Agent, then restart Sancho from a new terminal.";
        _hint.Text = hasProviders ? "Enter: choose   Esc: cancel" : "Esc: cancel";
        _error.Text = string.Empty;
        _filter.Visible = false;
        ShowRows(_installedProviders.Select(provider => new Row(provider.Name)).ToList(), hasProviders ? _providerIndex : null);
    }

    private void ShowDirectoryStep()
    {
        Step = NewAgentStep.Directory;
        ShowDirectoryHeading();
        _note.Text = string.Empty;
        _hint.Text = _providerSkipped
            ? "Enter: open or choose   ←: parent   →: open folder   Type to filter or paste a full path   Esc: cancel"
            : "Enter: open or choose   ←: parent   →: open folder   Type to filter or paste a full path   Esc: back";
        _filter.Visible = true;
        _filter.Text = string.Empty;
        Open(_folder);
        _filter.SetFocus();
    }

    private void ShowDirectoryHeading() => _heading.Text = $"Directory: {_folder}";

    private void ShowPermissionsStep()
    {
        Step = NewAgentStep.Permissions;
        var options = ChosenProvider.PermissionOptions;
        var labelWidth = options.Max(option => option.Label.Length);
        _heading.Text = $"Permissions for {ChosenProvider.Name}";
        _note.Text = "Nothing can be approved during a Turn, so anything these permissions don't allow is refused.";
        _hint.Text = "Enter: create   Esc: back";
        _error.Text = string.Empty;
        _filter.Visible = false;
        ShowRows(options.Select(option => new Row($"{option.Label.PadRight(labelWidth)}  {option.Explanation}")).ToList(), 0);
    }

    // Makes folder the current folder and lists it. If it can't be listed, the current folder and its rows stay, and the error says why.
    private void Open(string folder)
    {
        try
        {
            _subfolders = ListSubfolders(folder);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            _error.Text = $"Can't open {folder}: {exception.Message}";
            ShowFolderRows(_filter.Text);
            return;
        }

        _folder = folder;
        ShowDirectoryHeading();
        _error.Text = string.Empty;
        _filter.Text = string.Empty;
        ShowFolderRows(string.Empty);
    }

    private void ShowFolderRows(string filter)
    {
        var rows = new List<Row> { new("Use this directory") };
        if (Path.GetDirectoryName(_folder) is { } parent)
        {
            rows.Add(new Row("..", parent, IsParent: true));
        }

        var firstMatch = rows.Count;
        rows.AddRange(_subfolders
            .Where(subfolder => subfolder.Name.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .Select(subfolder => new Row(subfolder.Name + Path.DirectorySeparatorChar, subfolder.FullPath)));

        var selected = filter.Length > 0 && rows.Count > firstMatch ? firstMatch : 0;
        ShowRows(rows, selected);
    }

    private void ShowRows(List<Row> rows, int? selected)
    {
        _rows = rows;
        _list.SetSource(new ObservableCollection<string>(rows.Select(row => row.Label)));
        _list.SelectedItem = selected;
    }

    // A label that cuts long text at its edge. Word wrap would move a path without spaces to a second row that is never shown.
    private static Label Line(Pos y)
    {
        var label = new Label { X = 0, Y = y, Width = Dim.Fill() };
        label.TextFormatter.WordWrap = false;
        return label;
    }

    private static List<(string Name, string FullPath)> ListSubfolders(string folder) =>
        Directory.EnumerateDirectories(folder, "*", new EnumerationOptions())
            .Select(path => (Name: Path.GetFileName(path), FullPath: path))
            .OrderBy(subfolder => subfolder.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

    private static bool TryFullPath(string text, [NotNullWhen(true)] out string? folder)
    {
        var candidate = text.Trim().Trim('"').Trim();
        if (Path.IsPathFullyQualified(candidate) && Directory.Exists(candidate))
        {
            folder = Path.TrimEndingDirectorySeparator(Path.GetFullPath(candidate));
            return true;
        }

        folder = null;
        return false;
    }

    private sealed record Row(string Label, string? Path = null, bool IsParent = false);
}
