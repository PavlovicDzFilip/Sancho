namespace Sancho.Providers;

internal sealed class CodexProvider : IProvider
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

    public IConversation Open(string directory, PermissionOption permission, string? conversationId) =>
        throw new NotSupportedException("Sancho can't talk to Codex yet.");
}
