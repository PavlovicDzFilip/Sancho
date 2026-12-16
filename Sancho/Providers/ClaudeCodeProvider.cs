namespace Sancho.Providers;

internal sealed class ClaudeCodeProvider : IProvider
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
}
