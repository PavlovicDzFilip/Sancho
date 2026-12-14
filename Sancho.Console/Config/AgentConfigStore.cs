using System.Text.Json;
using Sancho.Console.Agents;

namespace Sancho.Console.Config;

public sealed class AgentConfigException(string message) : Exception(message);

public static class AgentConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void Save(IReadOnlyList<AgentConfig> entries, string? path = null)
    {
        path ??= SanchoPaths.AgentsFile;
        var json = JsonSerializer.Serialize(new AgentConfigDocument
        {
            Agents = entries.Select(entry => new AgentConfigJson
            {
                Name = entry.Name,
                Backend = entry.Backend,
                Directory = entry.Directory,
                SessionId = entry.SessionId,
                Permission = entry.Permission,
                AdditionalArguments = entry.AdditionalArguments.ToList(),
                Others = entry.Others
            }).ToList()
        }, JsonOptions);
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

    public static IReadOnlyList<AgentConfig>? Load(
        string launchDirectory,
        string? path = null,
        string? defaultBackend = null)
    {
        path ??= SanchoPaths.AgentsFile;
        if (!File.Exists(path) && string.Equals(path, SanchoPaths.AgentsFile, StringComparison.Ordinal))
        {
            var oldPath = Path.Combine(SanchoPaths.ConfigDir, "agents.json");
            if (File.Exists(oldPath))
                path = oldPath;
        }

        if (!File.Exists(path))
            return null;

        AgentConfigDocument? document;
        try
        {
            document = JsonSerializer.Deserialize<AgentConfigDocument>(File.ReadAllText(path), JsonOptions);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new AgentConfigException($"Could not load agents file '{path}': {ex.Message}");
        }

        if (document?.Agents is null)
            throw new AgentConfigException($"Invalid agents file '{path}': expected an 'agents' array.");

        var entries = new List<AgentConfig>(document.Agents.Count);
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var stored in document.Agents)
        {
            if (string.IsNullOrWhiteSpace(stored.Name) || string.IsNullOrWhiteSpace(stored.Directory))
                throw new AgentConfigException("Every saved agent needs a name and directory.");
            if (!names.Add(stored.Name.Trim()))
                throw new AgentConfigException($"Duplicate agent name '{stored.Name.Trim()}'.");
            if (!string.IsNullOrWhiteSpace(stored.Mode)
                && !string.Equals(stored.Mode.Trim(), "agent", StringComparison.OrdinalIgnoreCase))
                throw new AgentConfigException(
                    $"Agent '{stored.Name.Trim()}' has an unsupported mode '{stored.Mode}'.");
            if (stored.AdditionalArguments?.Any(string.IsNullOrWhiteSpace) == true)
                throw new AgentConfigException(
                    $"Agent '{stored.Name.Trim()}' has an empty token in additionalArguments.");

            string directory;
            try
            {
                directory = Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(stored.Directory, launchDirectory));
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException)
            {
                throw new AgentConfigException($"Invalid directory for agent '{stored.Name}': {ex.Message}");
            }

            entries.Add(new AgentConfig(
                stored.Name.Trim(),
                (string.IsNullOrWhiteSpace(stored.Backend) ? defaultBackend : stored.Backend)?.Trim()
                .ToLowerInvariant() ?? "",
                directory)
            {
                SessionId = string.IsNullOrWhiteSpace(stored.SessionId ?? stored.Thread)
                    ? null
                    : (stored.SessionId ?? stored.Thread)!.Trim(),
                Permission = string.IsNullOrWhiteSpace(stored.Permission ?? stored.PermissionMode)
                    ? null
                    : (stored.Permission ?? stored.PermissionMode)!.Trim().ToLowerInvariant(),
                AdditionalArguments = stored.AdditionalArguments ?? [],
                Others = stored.Others ?? false
            });
        }

        return entries.Count == 0 ? null : entries;
    }

    internal static string NameFor(string directory)
    {
        var leaf = Path.GetFileName(directory);
        return string.IsNullOrEmpty(leaf) ? directory : leaf;
    }
}

internal sealed class AgentConfigDocument
{
    public List<AgentConfigJson>? Agents { get; set; }
}

internal sealed class AgentConfigJson
{
    public string? Name { get; set; }
    public string? Backend { get; set; }
    public string? Directory { get; set; }
    public string? SessionId { get; set; }
    public string? Thread { get; set; }
    public string? Permission { get; set; }
    public string? PermissionMode { get; set; }
    public List<string>? AdditionalArguments { get; set; }
    public bool? Others { get; set; }
    public string? Mode { get; set; }
}