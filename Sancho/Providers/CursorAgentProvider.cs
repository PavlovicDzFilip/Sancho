using System.Globalization;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Sancho.Providers;

internal sealed partial class CursorAgentProvider(TimeProvider time, ILogger<CursorAgentProvider> logger) : IProvider
{
    private static readonly IReadOnlyList<PermissionOption> Options =
    [
        new("default", "Default", "Edits files; commands its settings don't allow are refused.", []),
        new("force", "Force", "Runs every command without asking.", ["--force"]),
    ];

    public string Id => "cursor";

    public string Name => "Cursor Agent";

    public IReadOnlyList<PermissionOption> PermissionOptions => Options;

    public bool IsInstalled() => PathSearch.Find("cursor-agent") is not null || PathSearch.Find("agent") is not null;

    // A native cursor-agent.exe runs directly. The installer puts cursor-agent.cmd and cursor-agent.ps1 shims on PATH, and agent.cmd and
    // agent.ps1 too. Process.Start can't run a .ps1, and cmd.exe mangles arguments, so Sancho runs node on index.js as the shims do: from
    // the shim's own folder if both are there, otherwise from the newest version folder under versions that has both. The shims also set
    // CURSOR_INVOKED_AS, which only changes the command name in Cursor Agent's messages, and NODE_COMPILE_CACHE; Sancho sets neither.
    internal static ProviderLaunch? FindLaunch(string? path)
    {
        var shim = PathSearch.Find("cursor-agent", path) ?? PathSearch.Find("agent", path);
        if (shim is null)
        {
            return null;
        }

        if (Path.GetExtension(shim).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new ProviderLaunch(shim, []);
        }

        var folder = Path.GetDirectoryName(shim)!;
        foreach (var candidate in new[] { folder }.Concat(VersionFolders(Path.Combine(folder, "versions"))))
        {
            var node = Path.Combine(candidate, "node.exe");
            var entryPoint = Path.Combine(candidate, "index.js");
            if (File.Exists(node) && File.Exists(entryPoint))
            {
                return new ProviderLaunch(node, [entryPoint]);
            }
        }

        return null;
    }

    // A cursor-agent that can't be found fails when the Turn starts, with an error in History.
    public IConversation Open(string directory, PermissionOption permission, string? conversationId) =>
        new CursorAgentConversation(
            FindLaunch(Environment.GetEnvironmentVariable("PATH")) ?? new ProviderLaunch("cursor-agent", []),
            directory, permission, conversationId, time, logger);

    // The version folders under versions, newest first: by the date in the name, then by the build time.
    private static IEnumerable<string> VersionFolders(string versions)
    {
        string[] folders;
        try
        {
            folders = Directory.GetDirectories(versions);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        return folders
            .Select(folder => (Folder: folder, Version: VersionFolderName().Match(Path.GetFileName(folder))))
            .Where(item => item.Version.Success)
            .OrderByDescending(item => int.Parse(item.Version.Groups["year"].Value, CultureInfo.InvariantCulture))
            .ThenByDescending(item => int.Parse(item.Version.Groups["month"].Value, CultureInfo.InvariantCulture))
            .ThenByDescending(item => int.Parse(item.Version.Groups["day"].Value, CultureInfo.InvariantCulture))
            .ThenByDescending(item => item.Version.Groups["time"].Value, StringComparer.Ordinal)
            .Select(item => item.Folder);
    }

    [GeneratedRegex("""^(?<year>[0-9]{4})\.(?<month>[0-9]{1,2})\.(?<day>[0-9]{1,2})(?<time>-[0-9]{2}-[0-9]{2}-[0-9]{2})?-[a-f0-9]+$""", RegexOptions.IgnoreCase)]
    private static partial Regex VersionFolderName();
}
