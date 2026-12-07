using System.Text;
using Sancho.Console.Agents;

namespace Sancho.Console;

internal enum AgentCreationStage
{
    Backend,
    Permission,
    Directory,
}

internal enum AgentCreationDirectoryRowKind
{
    UseCurrent,
    Parent,
    Child,
}

internal sealed record AgentCreationDirectoryRow(
    AgentCreationDirectoryRowKind Kind,
    string Label,
    string? Path,
    bool Available);

internal abstract record AgentCreationChoice(string Directory)
{
    internal sealed record BackendChoice(
        string Backend,
        string Directory,
        string PermissionMode,
        IReadOnlyList<string> AdditionalArguments,
        bool MeetingMode = false) : AgentCreationChoice(Directory)
    {
        internal BackendChoice(string backend, string directory)
            : this(backend, directory, "default", Array.Empty<string>()) { }
    }
    internal sealed record NotesChoice(string Directory) : AgentCreationChoice(Directory);
}

/// <summary>State and navigation rules for the modal New Agent picker.</summary>
internal sealed class AgentCreationDialog
{
    private readonly string[] _backends;
    private readonly bool _notesMode;
    private readonly bool _meetingModeAvailable;
    private readonly List<string> _additionalArguments = [];
    private readonly StringBuilder _rawArgumentBuffer = new();
    private readonly HashSet<string> _occupiedDirectories;
    private readonly Func<string, bool> _directoryExists;
    private readonly Func<string, string[]> _getDirectories;
    private readonly StringComparer _pathComparer;
    private int _selectedIndex;
    private int _selectedPermissionIndex;
    private bool _meetingMode;

    internal AgentCreationDialog(
        IReadOnlyList<string> backends,
        string? defaultBackend,
        string launchDirectory,
        IEnumerable<string> occupiedDirectories,
        Func<string, bool>? directoryExists = null,
        Func<string, string[]>? getDirectories = null,
        bool notesMode = false,
        bool meetingModeAvailable = false,
        bool meetingModeDefault = false)
    {
        _backends = backends.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _notesMode = notesMode;
        _meetingModeAvailable = !notesMode && meetingModeAvailable;
        _meetingMode = _meetingModeAvailable && meetingModeDefault;
        _directoryExists = directoryExists ?? Directory.Exists;
        _getDirectories = getDirectories ?? Directory.GetDirectories;
        _pathComparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        _occupiedDirectories = occupiedDirectories
            .Select(NormalizeDirectory)
            .ToHashSet(_pathComparer);
        CurrentDirectory = NormalizeDirectory(launchDirectory);
        Stage = notesMode ? AgentCreationStage.Directory : AgentCreationStage.Backend;
        _selectedIndex = Array.FindIndex(
            _backends,
            backend => string.Equals(backend, defaultBackend, StringComparison.OrdinalIgnoreCase));
        if (_selectedIndex < 0)
            _selectedIndex = 0;
        RefreshDirectoryRows();
        if (!_notesMode && _backends.Length == 0)
            Error = "No supported agent CLIs were found on PATH.";
    }

    internal AgentCreationStage Stage { get; private set; }
    internal int SelectedIndex => _selectedIndex;
    internal string CurrentDirectory { get; private set; }
    internal string? Error { get; private set; }
    internal bool NotesMode => _notesMode;
    internal AgentCreationChoice? Choice { get; private set; }
    internal bool IsCancelled { get; private set; }
    internal IReadOnlyList<string> Backends => _backends;
    internal IReadOnlyList<AgentCreationDirectoryRow> DirectoryRows { get; private set; } = [];

    internal void MoveSelection(int delta)
    {
        Error = null;
        if (!Enum.IsDefined(Stage))
            throw new InvalidOperationException($"Unknown creation stage value: {(int)Stage}.");

#pragma warning disable CS8524 // Undefined enum values are rejected above; CS8509 still catches new named stages.
        var count = Stage switch
        {
            AgentCreationStage.Backend => _backends.Length,
            AgentCreationStage.Permission => PermissionChoices.Count,
            AgentCreationStage.Directory => DirectoryRows.Count,
        };
#pragma warning restore CS8524
        if (count == 0)
            return;

        _selectedIndex = Math.Clamp(_selectedIndex + delta, 0, count - 1);
    }

    internal void Confirm()
    {
        Error = null;
        if (Stage == AgentCreationStage.Backend)
        {
            if (_backends.Length == 0)
            {
                Error = "Install a supported agent CLI, then try again.";
                return;
            }

            _backendIndex = _selectedIndex;
            Stage = AgentCreationStage.Permission;
            _selectedIndex = 0;
            return;
        }

        if (Stage == AgentCreationStage.Permission)
        {
            if (_rawArgumentBuffer.Length > 0)
            {
                if (!TryTokenizeOptions(_rawArgumentBuffer.ToString(), out var arguments, out var error))
                {
                    Error = error;
                    return;
                }

                if (arguments.Length == 0)
                {
                    Error = "Enter one or more backend options.";
                    return;
                }

                _additionalArguments.AddRange(arguments);
                _rawArgumentBuffer.Clear();
                Error = null;
                return;
            }

            _selectedPermissionIndex = Math.Clamp(_selectedIndex, 0, PermissionChoices.Count - 1);
            Stage = AgentCreationStage.Directory;
            _selectedIndex = 0;
            RefreshDirectoryRows();
            return;
        }

        if (_selectedIndex < 0 || _selectedIndex >= DirectoryRows.Count)
            return;

        var row = DirectoryRows[_selectedIndex];
        switch (row.Kind)
        {
            case AgentCreationDirectoryRowKind.Child:
                if (!row.Available)
                {
                    Error = "This directory is already assigned to an agent.";
                    return;
                }

                if (!_directoryExists(row.Path!))
                {
                    Error = "This directory no longer exists.";
                    RefreshDirectoryRows();
                    return;
                }

                Choice = _notesMode
                    ? new AgentCreationChoice.NotesChoice(row.Path!)
                    : CreateBackendChoice(row.Path!);
                return;
            case AgentCreationDirectoryRowKind.Parent:
                Navigate(row.Path!);
                return;
            case AgentCreationDirectoryRowKind.UseCurrent:
                if (!row.Available)
                {
                    Error = "This directory is already assigned to an agent.";
                    return;
                }

                if (!_directoryExists(CurrentDirectory))
                {
                    Error = "This directory no longer exists.";
                    RefreshDirectoryRows();
                    return;
                }

                Choice = _notesMode
                    ? new AgentCreationChoice.NotesChoice(CurrentDirectory)
                    : CreateBackendChoice(CurrentDirectory);
                return;
            default:
                throw new InvalidOperationException($"Unknown directory row: {row.Kind}.");
        }
    }

    internal void NavigateBack()
    {
        if (Stage != AgentCreationStage.Directory)
            return;

        var parent = Directory.GetParent(CurrentDirectory)?.FullName;
        if (parent is not null)
            Navigate(parent);
        else if (!_notesMode)
        {
            Stage = AgentCreationStage.Permission;
            _selectedIndex = _selectedPermissionIndex;
        }
    }

    internal void NavigateForward()
    {
        if (Stage != AgentCreationStage.Directory || _selectedIndex < 0 || _selectedIndex >= DirectoryRows.Count)
            return;

        var row = DirectoryRows[_selectedIndex];
        if (row.Kind == AgentCreationDirectoryRowKind.Child)
            Navigate(row.Path!);
    }

    internal void Cancel()
    {
        IsCancelled = true;
        Choice = null;
    }

    internal void PrepareRetry(string error)
    {
        Choice = null;
        Stage = _notesMode ? AgentCreationStage.Directory : AgentCreationStage.Backend;
        _selectedIndex = _notesMode ? 0 : _backendIndex;
        Error = error;
    }

    internal string SelectedBackend
        => _selectedBackendIndex >= 0 ? _backends[_selectedBackendIndex] : "";

    internal IReadOnlyList<AgentPermissionChoice> PermissionChoices
        => _notesMode ? Array.Empty<AgentPermissionChoice>() : AgentPermissionModes.ForBackend(SelectedBackend);

    internal int SelectedPermissionIndex => _selectedPermissionIndex;
    internal string PermissionMode => PermissionChoices[SelectedPermissionChoiceIndex].Value;
    internal string PermissionLabel => PermissionChoices[SelectedPermissionChoiceIndex].Label;
    internal IReadOnlyList<string> AdditionalArguments => _additionalArguments;
    internal string RawArgumentBuffer => _rawArgumentBuffer.ToString();
    internal bool MeetingModeAvailable => _meetingModeAvailable;
    internal bool MeetingMode => _meetingMode;
    internal string MeetingModeUnavailableHint
        => "System audio capture is unavailable on this platform.";

    internal int BackendIndex => _backendIndex;

    private int SelectedPermissionChoiceIndex
        => Stage == AgentCreationStage.Permission ? _selectedIndex : _selectedPermissionIndex;

    internal void InsertRawArgumentCharacter(char character)
    {
        if (Stage == AgentCreationStage.Permission && !char.IsControl(character))
            _rawArgumentBuffer.Append(character);
    }

    internal void ToggleMeetingMode()
    {
        if (Stage == AgentCreationStage.Directory && _meetingModeAvailable)
            _meetingMode = !_meetingMode;
    }

    internal void RemoveRawArgumentCharacter()
    {
        if (Stage == AgentCreationStage.Permission && _rawArgumentBuffer.Length > 0)
            _rawArgumentBuffer.Length--;
        else if (Stage == AgentCreationStage.Permission && _additionalArguments.Count > 0)
            _additionalArguments.RemoveAt(_additionalArguments.Count - 1);
    }

    internal bool IsDirectoryAvailable(string directory)
    {
        try
        {
            return !_notesMode || !_occupiedDirectories.Contains(NormalizeDirectory(directory));
        }
        catch (Exception ex) when (ex is ArgumentException or IOException or NotSupportedException)
        {
            return false;
        }
    }

    internal static bool DirectoriesEqual(string first, string second)
    {
        var comparer = OperatingSystem.IsWindows()
            ? StringComparer.OrdinalIgnoreCase
            : StringComparer.Ordinal;
        return comparer.Equals(NormalizeDirectory(first), NormalizeDirectory(second));
    }

    private int _selectedBackendIndex => Stage == AgentCreationStage.Backend
        ? _selectedIndex
        : _backendIndex;

    private int _backendIndex;

    private AgentCreationChoice.BackendChoice CreateBackendChoice(string directory)
        => new(_backends[_backendIndex], directory, PermissionMode, _additionalArguments.ToArray(), _meetingMode);

    private static bool TryTokenizeOptions(string text, out string[] arguments, out string? error)
    {
        var parsed = new List<string>();
        var argument = new StringBuilder();
        var quote = '\0';
        var started = false;
        for (var index = 0; index < text.Length; index++)
        {
            var character = text[index];
            if (quote != '\0')
            {
                if (character == quote)
                {
                    quote = '\0';
                    continue;
                }

                if (character == '\\' && index + 1 < text.Length
                    && (text[index + 1] == quote || text[index + 1] == '\\'))
                    character = text[++index];

                argument.Append(character);
                continue;
            }

            if (character is '\'' or '"')
            {
                quote = character;
                started = true;
            }
            else if (char.IsWhiteSpace(character))
            {
                if (started)
                {
                    parsed.Add(argument.ToString());
                    argument.Clear();
                    started = false;
                }
            }
            else
            {
                argument.Append(character);
                started = true;
            }
        }

        if (quote != '\0')
        {
            arguments = [];
            error = "Close the quote in the backend options.";
            return false;
        }

        if (started)
            parsed.Add(argument.ToString());
        if (parsed.Any(string.IsNullOrWhiteSpace))
        {
            arguments = [];
            error = "Backend options cannot contain an empty argument.";
            return false;
        }

        arguments = parsed.ToArray();
        error = null;
        return true;
    }

    private void Navigate(string directory)
    {
        try
        {
            var normalized = NormalizeDirectory(directory);
            if (!_directoryExists(normalized))
            {
                Error = $"Directory '{normalized}' does not exist.";
                return;
            }

            CurrentDirectory = normalized;
            _selectedIndex = 0;
            RefreshDirectoryRows();
            Error = null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Error = $"Could not open directory: {ex.Message}";
        }
    }

    private void RefreshDirectoryRows()
    {
        try
        {
            if (!_directoryExists(CurrentDirectory))
            {
                DirectoryRows = [new AgentCreationDirectoryRow(
                    AgentCreationDirectoryRowKind.UseCurrent, "Use this directory", CurrentDirectory, false)];
                Error = $"Directory '{CurrentDirectory}' does not exist.";
                return;
            }

            var rows = new List<AgentCreationDirectoryRow>
            {
                new(
                    AgentCreationDirectoryRowKind.UseCurrent,
                    "Use this directory",
                    CurrentDirectory,
                    IsDirectoryAvailable(CurrentDirectory)),
            };

            rows.AddRange(_getDirectories(CurrentDirectory)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .Select(path => new AgentCreationDirectoryRow(
                    AgentCreationDirectoryRowKind.Child,
                    Path.GetFileName(path),
                    path,
                    IsDirectoryAvailable(path))));
            Error = null;
            DirectoryRows = rows;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Error = $"Could not list subdirectories: {ex.Message}";
            DirectoryRows = [new AgentCreationDirectoryRow(
                AgentCreationDirectoryRowKind.UseCurrent,
                "Use this directory",
                CurrentDirectory,
                IsDirectoryAvailable(CurrentDirectory))];
        }
    }

    private static string NormalizeDirectory(string directory)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
}
