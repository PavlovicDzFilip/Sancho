using System.Text.Json;
using System.Text.Json.Serialization;
using Sancho.Console.Agents;
using Sancho.Console.Transcription;

namespace Sancho.Console.Config;

/// <summary>Raised when <c>agents.json</c> is malformed or an entry is invalid; the run exits 2.</summary>
public sealed class RosterException(string message) : Exception(message);

/// <summary>One validated roster entry with its display name and resolved directory.</summary>
public sealed record AgentRosterEntry(
    string Name,
    string Directory,
    string? Backend,
    bool Others,
    string? Model,
    string? Thread)
{
    public string? PermissionMode { get; init; }
    public IReadOnlyList<string> AdditionalArguments { get; init; } = Array.Empty<string>();
}

/// <summary>The ordered entries plus the startup warnings the roster itself produced.</summary>
public sealed record AgentRosterLoadResult(
    IReadOnlyList<AgentRosterEntry> Entries,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Loads and validates <c>~/.sancho/agents.json</c> (honouring
/// <c>SANCHO_CONFIG_DIR</c>). An absent file or an empty <c>agents</c> array
/// means "no roster"; every other validation failure names the entry or file.
/// </summary>
public static class AgentRoster
{
    /// <summary>Atomically persists the current ordered roster.</summary>
    internal static void Save(IReadOnlyList<AgentRosterEntry> entries, string? path = null)
    {
        path ??= SanchoPaths.AgentsFile;
        var document = new AgentRosterDocument
        {
            Agents = entries.Select(entry => new AgentRosterJsonEntry
            {
                Name = entry.Name,
                Directory = entry.Directory,
                Thread = entry.Thread,
                Backend = entry.Backend,
                Mode = "agent",
                Others = entry.Others,
                Model = entry.Model,
                PermissionMode = entry.PermissionMode,
                AdditionalArguments = entry.AdditionalArguments.ToList(),
            }).Cast<AgentRosterJsonEntry?>().ToList(),
        };
        var json = JsonSerializer.Serialize(document, AgentRosterJsonContext.Default.AgentRosterDocument);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(directory);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    /// <summary>
    /// Loads the roster from <paramref name="path"/> (the user file by default)
    /// resolved against <paramref name="launchDirectory"/>; <c>null</c> when no
    /// roster is configured.
    /// </summary>
    public static AgentRosterLoadResult? Load(string launchDirectory, string? path = null)
    {
        path ??= SanchoPaths.AgentsFile;
        if (!File.Exists(path))
            return null;

        string json;
        try
        {
            json = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new RosterException($"Could not read agents file '{path}': {ex.Message}");
        }

        AgentRosterDocument? document;
        try
        {
            document = JsonSerializer.Deserialize(
                json, AgentRosterJsonContext.Default.AgentRosterDocument);
        }
        catch (JsonException ex)
        {
            var position = ex.LineNumber is { } line
                ? $" (line {line + 1}, position {(ex.BytePositionInLine ?? 0) + 1})"
                : "";
            throw new RosterException($"Invalid agents file '{path}'{position}: {ex.Message}");
        }

        if (document?.Agents is null)
            throw new RosterException(
                $"Invalid agents file '{path}': expected an 'agents' array.");
        if (document.Agents.Count == 0)
            return null;

        var hasLegacyNotesConfiguration = document.Agents.Any(HasLegacyNotesConfiguration);
        var parsed = new List<ParsedEntry>(document.Agents.Count);
        for (var index = 0; index < document.Agents.Count; index++)
        {
            var raw = document.Agents[index] ?? new AgentRosterJsonEntry();
            if (IsLegacyNotesEntry(raw))
                continue;

            var name = string.IsNullOrWhiteSpace(raw.Name) ? null : raw.Name.Trim();
            if (!string.IsNullOrWhiteSpace(raw.Mode)
                && !string.Equals(raw.Mode.Trim(), "agent", StringComparison.OrdinalIgnoreCase))
                throw EntryError(index, name, $"unknown mode '{raw.Mode}' (use 'agent').");
            if (string.IsNullOrWhiteSpace(raw.Directory))
                throw EntryError(index, name, "'directory' is required.");

            string directory;
            try
            {
                directory = Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(raw.Directory.Trim(), launchDirectory));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
            {
                throw EntryError(index, name, $"invalid directory '{raw.Directory}': {ex.Message}");
            }

            var thread = string.IsNullOrWhiteSpace(raw.Thread) ? null : raw.Thread.Trim();
            var backend = ParseBackend(index, name, raw.Backend);
            var permissionMode = ParsePermissionMode(index, name, backend, raw.PermissionMode);
            var rawArguments = raw.AdditionalArguments ?? [];
            if (rawArguments.Any(string.IsNullOrWhiteSpace))
                throw EntryError(index, name, "'additionalArguments' cannot contain null or empty tokens.");
            var additionalArguments = rawArguments.Select(argument => argument!).ToArray();
            if (backend == "dummy" && additionalArguments.Length > 0)
                throw EntryError(index, name, "the dummy backend does not accept additional arguments.");

            parsed.Add(new ParsedEntry(
                name,
                directory,
                backend,
                raw.Others ?? false,
                ParseModel(index, name, raw.Model),
                thread,
                permissionMode,
                additionalArguments));
        }

        var names = AssignNames(parsed);
        var entries = parsed
            .Select((entry, index) => new AgentRosterEntry(
                names[index], entry.Directory, entry.Backend,
                entry.Others, entry.Model, entry.Thread)
            {
                PermissionMode = entry.PermissionMode,
                AdditionalArguments = entry.AdditionalArguments,
            })
            .ToArray();

        if (hasLegacyNotesConfiguration)
        {
            try
            {
                Save(entries, path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                throw new RosterException(
                    $"Could not remove legacy Notes entries from agents file '{path}': {ex.Message}");
            }
        }

        return entries.Length == 0 ? null : new AgentRosterLoadResult(entries, []);
    }

    private static bool HasLegacyNotesConfiguration(AgentRosterJsonEntry? entry)
        => entry is not null && (entry.Notes.HasValue || IsLegacyNotesEntry(entry));

    private static bool IsLegacyNotesEntry(AgentRosterJsonEntry? entry)
        => entry is not null && (entry.Notes == true
            || string.Equals(entry.Mode?.Trim(), "notes", StringComparison.OrdinalIgnoreCase));

    private sealed record ParsedEntry(
        string? RawName,
        string Directory,
        string? Backend,
        bool Others,
        string? Model,
        string? Thread,
        string? PermissionMode,
        IReadOnlyList<string> AdditionalArguments);

    /// <summary>
    /// Rejects two entries resuming the same backend session. The backend is
    /// resolved (`entry.Backend ?? globalBackend`) because session ids are
    /// backend-scoped; a null backend cannot form a pair.
    /// </summary>
    internal static void ValidateThreads(
        IReadOnlyList<AgentRosterEntry> entries, string? globalBackend)
    {
        var seen = new HashSet<(string Backend, string Thread)>();
        for (var index = 0; index < entries.Count; index++)
        {
            var entry = entries[index];
            if (entry.Thread is null)
                continue;
            var backend = entry.Backend ?? globalBackend;
            if (backend is null)
                continue; // Program resolves or rejects a missing backend separately.
            if (!seen.Add((backend, entry.Thread)))
                throw new RosterException(
                    $"Duplicate agent thread '{entry.Thread}' for backend '{backend}' "
                    + $"in roster entry {Label(index, entry.Name)}.");
        }
    }

    /// <summary>
    /// One warning per entry whose roster model differs from the run's resolved
    /// model; the differing value is ignored, never applied.
    /// </summary>
    internal static IReadOnlyList<string> ModelWarnings(
        IReadOnlyList<AgentRosterEntry> entries, string runModel)
        => entries
            .Where(entry => entry.Model is not null
                && !string.Equals(entry.Model, runModel, StringComparison.OrdinalIgnoreCase))
            .Select(entry =>
                $"Agent '{entry.Name}': model '{entry.Model}' is ignored — this run uses '{runModel}'.")
            .ToArray();

    private static bool IsKnownBackend(string name) => AgentCatalog.IsKnownBackend(name);

    private static string? ParseBackend(int index, string? name, string? backend)
    {
        if (string.IsNullOrWhiteSpace(backend))
            return null;
        var normalized = backend.Trim().ToLowerInvariant();
        if (!IsKnownBackend(normalized))
            throw EntryError(index, name, $"unknown backend '{backend}'.");
        return normalized;
    }

    private static string? ParseModel(int index, string? name, string? model)
    {
        if (string.IsNullOrWhiteSpace(model))
            return null;
        var normalized = model.Trim().ToLowerInvariant();
        if (WhisperModels.TryGet(normalized) is null)
            throw EntryError(index, name,
                $"unknown model '{model}' (use {string.Join(", ", WhisperModels.SupportedSizes)}).");
        return normalized;
    }

    private static string? ParsePermissionMode(
        int index, string? name, string? backend, string? permissionMode)
    {
        if (string.IsNullOrWhiteSpace(permissionMode))
            return null;

        var normalized = permissionMode.Trim().ToLowerInvariant();
        if (!AgentPermissionModes.IsSupported(backend, normalized))
            throw EntryError(index, name,
                $"permission mode '{permissionMode}' is not supported for backend '{backend ?? "(inherited)"}'.");
        return normalized;
    }

    /// <summary>
    /// Explicit names are registered first, so they always win; a defaulted
    /// directory leaf that collides with a taken name gets the next
    /// <c>#N</c> suffix in roster order. Two explicit names that collide are
    /// an error.
    /// </summary>
    private static string[] AssignNames(IReadOnlyList<ParsedEntry> rows)
    {
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (var index = 0; index < rows.Count; index++)
        {
            if (rows[index].RawName is not { } explicitName)
                continue;
            if (!taken.Add(explicitName))
                throw new RosterException(
                    $"Duplicate agent name '{explicitName}' in roster entry {Label(index, explicitName)}.");
        }

        var names = new string[rows.Count];
        for (var index = 0; index < rows.Count; index++)
        {
            if (rows[index].RawName is { } explicitName)
            {
                names[index] = explicitName;
                continue;
            }

            var leaf = DisplayNameFor(rows[index].Directory);
            var candidate = leaf;
            for (var suffix = 2; !taken.Add(candidate); suffix++)
                candidate = $"{leaf}#{suffix}";
            names[index] = candidate;
        }

        return names;
    }

    /// <summary>A directory's display name: its leaf, or the whole path for a filesystem root.</summary>
    internal static string DisplayNameFor(string directory)
    {
        var leaf = Path.GetFileName(directory);
        return string.IsNullOrEmpty(leaf) ? directory : leaf;
    }

    private static RosterException EntryError(int index, string? name, string message)
        => new($"Invalid agent roster entry {Label(index, name)}: {message}");

    private static string Label(int index, string? name)
        => string.IsNullOrWhiteSpace(name) ? $"#{index + 1}" : $"'{name}' (#{index + 1})";
}

internal sealed class AgentRosterDocument
{
    public List<AgentRosterJsonEntry?>? Agents { get; set; }
}

internal sealed class AgentRosterJsonEntry
{
    public string? Name { get; set; }
    public string? Directory { get; set; }
    public string? Thread { get; set; }
    public string? Backend { get; set; }
    public string? Mode { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? Notes { get; set; }
    public bool? Others { get; set; }
    public string? Model { get; set; }
    public string? PermissionMode { get; set; }
    public List<string>? AdditionalArguments { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AgentRosterDocument))]
internal partial class AgentRosterJsonContext : JsonSerializerContext;
