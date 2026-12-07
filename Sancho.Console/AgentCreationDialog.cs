namespace Sancho.Console;

internal enum AgentCreationStage
{
    Backend,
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
    internal sealed record BackendChoice(string Backend, string Directory) : AgentCreationChoice(Directory);
    internal sealed record NotesChoice(string Directory) : AgentCreationChoice(Directory);
}

/// <summary>State and navigation rules for the modal New Agent picker.</summary>
internal sealed class AgentCreationDialog
{
    private readonly string[] _backends;
    private readonly bool _notesMode;
    private readonly HashSet<string> _occupiedDirectories;
    private readonly Func<string, bool> _directoryExists;
    private readonly Func<string, string[]> _getDirectories;
    private readonly StringComparer _pathComparer;
    private int _selectedIndex;

    internal AgentCreationDialog(
        IReadOnlyList<string> backends,
        string? defaultBackend,
        string launchDirectory,
        IEnumerable<string> occupiedDirectories,
        Func<string, bool>? directoryExists = null,
        Func<string, string[]>? getDirectories = null,
        bool notesMode = false)
    {
        _backends = backends.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        _notesMode = notesMode;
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
        var count = Stage == AgentCreationStage.Backend ? _backends.Length : DirectoryRows.Count;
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
            Stage = AgentCreationStage.Directory;
            _selectedIndex = 0;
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
                    : new AgentCreationChoice.BackendChoice(_backends[_selectedBackendIndex], row.Path!);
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
                    : new AgentCreationChoice.BackendChoice(_backends[_selectedBackendIndex], CurrentDirectory);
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

    internal int BackendIndex => _backendIndex;

    internal bool IsDirectoryAvailable(string directory)
    {
        try
        {
            return !_occupiedDirectories.Contains(NormalizeDirectory(directory));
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
                    !_occupiedDirectories.Contains(CurrentDirectory)),
            };

            rows.AddRange(_getDirectories(CurrentDirectory)
                .OrderBy(Path.GetFileName, StringComparer.OrdinalIgnoreCase)
                .Select(path => new AgentCreationDirectoryRow(
                    AgentCreationDirectoryRowKind.Child,
                    Path.GetFileName(path),
                    path,
                    !_occupiedDirectories.Contains(NormalizeDirectory(path)))));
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
                !_occupiedDirectories.Contains(CurrentDirectory))];
        }
    }

    private static string NormalizeDirectory(string directory)
        => Path.TrimEndingDirectorySeparator(Path.GetFullPath(directory));
}
