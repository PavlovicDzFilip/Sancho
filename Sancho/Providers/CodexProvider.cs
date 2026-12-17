using Microsoft.Extensions.Logging;

namespace Sancho.Providers;

internal sealed class CodexProvider(TimeProvider time, ILogger<CodexProvider> logger) : IProvider
{
    private static readonly IReadOnlyList<PermissionOption> Options =
    [
        new("read-only", "Read only", "Reads files and runs commands that change nothing.", ["--sandbox", "read-only"]),
        new("workspace-write", "Workspace write", "Edits files and runs commands inside the directory.", ["--sandbox", "workspace-write"]),
        new("full-access", "Full access", "No sandbox and no approvals.", ["--dangerously-bypass-approvals-and-sandbox"]),
    ];

    public string Id => "codex";

    public string Name => "Codex";

    public IReadOnlyList<PermissionOption> PermissionOptions => Options;

    public bool IsInstalled() => PathSearch.Find("codex") is not null;

    // A native codex.exe runs directly. An npm install puts codex.cmd and codex.ps1 shims on PATH instead: Process.Start can't run
    // a .ps1, and cmd.exe mangles arguments, so Sancho runs node on the install's entry point, as the shims do.
    internal static ProviderLaunch? FindLaunch(string? path)
    {
        if (PathSearch.Find("codex", path) is not { } codex)
        {
            return null;
        }

        if (Path.GetExtension(codex).Equals(".exe", StringComparison.OrdinalIgnoreCase))
        {
            return new ProviderLaunch(codex, []);
        }

        var folder = Path.GetDirectoryName(codex)!;
        var entryPoint = Path.Combine(folder, "node_modules", "@openai", "codex", "bin", "codex.js");
        if (!File.Exists(entryPoint))
        {
            return null;
        }

        // Like the shims, a node.exe in the shim's own folder comes before the one on PATH.
        string? node = Path.Combine(folder, "node.exe");
        if (!File.Exists(node))
        {
            node = PathSearch.Find("node", path);
        }

        return node is null ? null : new ProviderLaunch(node, [entryPoint]);
    }

    // A codex that can't be found fails when the Turn starts, with an error in History.
    public IConversation Open(string directory, PermissionOption permission, string? conversationId) =>
        new CodexConversation(
            FindLaunch(Environment.GetEnvironmentVariable("PATH")) ?? new ProviderLaunch("codex", []), directory, permission, conversationId, time, logger);
}
