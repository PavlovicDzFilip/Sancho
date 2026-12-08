using System.Text.Json;

namespace Sancho.Console.Config;

/// <summary>Raised when the user config file is invalid.</summary>
public sealed class ConfigException(string message) : Exception(message);

/// <summary>Loads and saves Sancho's user config (<c>~/.sancho/config.json</c>).</summary>
public static class ConfigStore
{
    /// <summary>
    /// Loads the config file. A missing file yields defaults; malformed JSON
    /// fails fast with the file path instead of silently resetting.
    /// </summary>
    public static SanchoConfig Load()
    {
        var path = SanchoPaths.ConfigFile;
        if (!File.Exists(path))
            return new SanchoConfig();

        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(path), SanchoConfigJsonContext.Default.SanchoConfig)
                ?? new SanchoConfig();
        }
        catch (JsonException ex)
        {
            throw new ConfigException($"Invalid config file '{path}': {ex.Message}");
        }
    }

    /// <summary>Writes the config file atomically, creating the directory if needed.</summary>
    public static void Save(SanchoConfig config)
    {
        var path = SanchoPaths.ConfigFile;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);

        var json = JsonSerializer.Serialize(config, SanchoConfigJsonContext.Default.SanchoConfig);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, json);
        File.Move(tmp, path, overwrite: true);
    }

}
