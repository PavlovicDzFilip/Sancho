namespace Sancho.Console.Config;

public static class SanchoPaths
{
    public const string ConfigDirEnvVar = "SANCHO_CONFIG_DIR";


    public static string ConfigDir =>
        Environment.GetEnvironmentVariable(ConfigDirEnvVar) is { Length: > 0 } dir
            ? Path.GetFullPath(dir)
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sancho");


    public static string ConfigFile => Path.Combine(ConfigDir, "config.json");


    public static string AgentsFile => Path.Combine(ConfigDir, "agents.json");


    public static string ModelsDir => Path.Combine(ConfigDir, "models");
}