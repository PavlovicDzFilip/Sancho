namespace Sancho;

internal static class PathSearch
{
    // Fixed rather than read from PATHEXT: these are the forms Sancho can launch (a native .exe, or the .cmd and .ps1 shims
    // npm installs), and PATH is the only environment variable Sancho reads.
    private static readonly string[] Extensions = [".exe", ".cmd", ".ps1"];

    public static string? Find(string command) => Find(command, Environment.GetEnvironmentVariable("PATH"));

    public static string? Find(string command, string? path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return null;
        }

        foreach (var entry in path.Split(Path.PathSeparator))
        {
            var directory = entry.Trim().Trim('"').Trim();
            if (directory.Length == 0)
            {
                continue;
            }

            foreach (var extension in Extensions)
            {
                var candidate = Path.Combine(directory, command + extension);
                if (File.Exists(candidate))
                {
                    return Path.GetFullPath(candidate);
                }
            }
        }

        return null;
    }
}
