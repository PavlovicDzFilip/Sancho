using Sancho.Providers;
using Sancho.Storage;

namespace Sancho.Agents;

internal sealed class Agent(
    Guid id, string name, IProvider provider, string directory, PermissionOption permission,
    bool meMuted, bool othersMuted, string? conversationId, string? unavailableReason)
{
    public Guid Id { get; } = id;
    public string Name { get; set; } = name;
    public IProvider Provider { get; } = provider;
    public string Directory { get; } = directory;
    public PermissionOption Permission { get; } = permission;
    public bool MeMuted { get; } = meMuted;
    public bool OthersMuted { get; } = othersMuted;
    public string? ConversationId { get; } = conversationId;
    public string? UnavailableReason { get; } = unavailableReason;
    public bool IsUnavailable => UnavailableReason is not null;

    public AgentRecord ToRecord() => new(Id, Name, Provider.Id, Directory, Permission.Id, MeMuted, OthersMuted, ConversationId);
}
