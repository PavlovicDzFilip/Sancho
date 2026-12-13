using System.Text.Json;

namespace Sancho.Console.Config;

public sealed class ConfigException(string message) : Exception(message);

public static class ConfigStore
{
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
