namespace Sancho.Storage;

internal sealed record AgentRecord(
    Guid Id, string Name, string Provider, string Directory, string Permission,
    bool MeMuted, bool OthersMuted, string? ConversationId);
