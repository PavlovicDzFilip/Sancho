namespace Sancho.Providers;

internal interface IProvider
{
    // The provider value saved in agents.json, such as "claude".
    string Id { get; }

    string Name { get; }

    IReadOnlyList<PermissionOption> PermissionOptions { get; }

    bool IsInstalled();

    // Starts nothing: the Provider runs only when a Turn starts. conversationId is null for a new Conversation.
    // Throws NotSupportedException when Sancho can't talk to this Provider yet.
    IConversation Open(string directory, PermissionOption permission, string? conversationId);
}
