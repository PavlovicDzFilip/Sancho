namespace Sancho.Providers;

internal sealed class CursorAgentProvider : IProvider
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

    public IConversation Open(string directory, PermissionOption permission, string? conversationId) =>
        throw new NotSupportedException("Sancho can't talk to Cursor Agent yet.");
}
