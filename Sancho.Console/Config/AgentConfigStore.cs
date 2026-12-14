using System.Text.Json;

namespace Sancho.Console.Config;

public sealed class AgentConfigException(string message) : Exception(message);

public static class AgentConfigStore
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static void Save(IReadOnlyList<AgentConfig> entries)
    {
        var path = SanchoPaths.AgentsFile;
        var json = JsonSerializer.Serialize(entries, JsonOptions);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");
        try
        {
            var directory = Path.GetDirectoryName(Path.GetFullPath(path))!;
            Directory.CreateDirectory(directory);
            File.WriteAllText(temporary, json);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }

    public static async Task<IReadOnlyList<AgentConfig>> LoadAsync()
    {
        var path = SanchoPaths.AgentsFile;
        if (!File.Exists(path))
        {
            return Array.Empty<AgentConfig>();
        }

        try
        {
            return await JsonSerializer.DeserializeAsync<AgentConfig[]>(new FileStream(path, FileMode.Open),
                JsonOptions) ??  Array.Empty<AgentConfig>();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            throw new AgentConfigException($"Could not load agents file '{path}': {ex.Message}");
        }
    }

    internal static string NameFor(string directory)
    {
        var leaf = Path.GetFileName(directory);
        return string.IsNullOrEmpty(leaf) ? directory : leaf;
    }
}