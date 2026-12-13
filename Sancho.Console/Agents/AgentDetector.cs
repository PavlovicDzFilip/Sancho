namespace Sancho.Console.Agents;

public static class AgentDetector
{
    public static readonly (string Name, string Executable, string InstallHint)[] Supported =
    [
        ("claude", "claude", "Install the Claude CLI: https://docs.anthropic.com/en/docs/claude-code/setup"),
        ("cursor", "cursor-agent", "Install Cursor from cursor.com"),
        ("hermes", "hermes", "Install hermes from hermes.dev"),
        ("codex", "codex", "Install the Codex CLI from OpenAI")
    ];


    public static bool IsOnPath(string executable, string? pathEnv = null)
    {
        var path = pathEnv ?? Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(path))
            return false;

        var extensions = OperatingSystem.IsWindows() ? WindowsExtensions() : [""];

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            foreach (var ext in extensions)
            {
                var full = Path.Combine(dir, executable + ext);
                if (!File.Exists(full))
                    continue;

                if (!OperatingSystem.IsWindows())
                {
                    var mode = File.GetUnixFileMode(full);
                    if ((mode & (UnixFileMode.UserExecute | UnixFileMode.GroupExecute |
                                 UnixFileMode.OtherExecute)) == 0)
                        continue;
                }

                return true;
            }
        }

        return false;
    }


    internal static IReadOnlyList<string> InstalledBackends(string? pathEnv = null)
        => Supported
            .Where(agent => IsOnPath(agent.Executable, pathEnv))
            .Select(agent => agent.Name)
            .ToArray();


    private static string[] WindowsExtensions()
    {
        var pathext = Environment.GetEnvironmentVariable("PATHEXT");
        var exts = string.IsNullOrEmpty(pathext)
            ? [".EXE", ".CMD", ".BAT", ".COM"]
            : pathext.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return [.. exts, ""];
    }
}