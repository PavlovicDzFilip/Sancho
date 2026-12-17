using Microsoft.Extensions.Logging;

namespace Sancho.Providers;

internal sealed class ClaudeCodeProvider(TimeProvider time, ILogger<ClaudeCodeProvider> logger) : IProvider
{
    private static readonly IReadOnlyList<PermissionOption> Options =
    [
        new("default", "Default", "Reads and searches; anything that needs approval is refused.", ["--permission-mode", "manual"]),
        new("accept-edits", "Accept edits", "Also edits files; commands that need approval are refused.", ["--permission-mode", "acceptEdits"]),
        new("plan-only", "Plan only", "Plans without changing anything.", ["--permission-mode", "plan"]),
        new("bypass-permissions", "Bypass permissions", "Does everything without asking.", ["--permission-mode", "bypassPermissions"]),
    ];

    public string Id => "claude";

    public string Name => "Claude Code";

    public IReadOnlyList<PermissionOption> PermissionOptions => Options;

    public bool IsInstalled() => PathSearch.Find("claude") is not null;

    // A missing claude fails when the Turn starts, with an error in History.
    public IConversation Open(string directory, PermissionOption permission, string? conversationId) =>
        new ClaudeCodeConversation(PathSearch.Find("claude") ?? "claude", directory, permission, conversationId, time, logger);
}
