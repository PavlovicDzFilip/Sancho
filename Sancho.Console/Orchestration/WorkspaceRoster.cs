namespace Sancho.Console.Orchestration;

/// <summary>
/// Pure lookup over the ordered workspaces: by agent id, by stream id, and the
/// first healthy entry. It owns no selection; selection lives in the display.
/// </summary>
internal sealed class WorkspaceRoster
{
    private readonly IReadOnlyList<AgentWorkspace> _workspaces;
    private readonly Dictionary<string, AgentWorkspace> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AgentWorkspace> _byStreamId = new(StringComparer.Ordinal);

    internal WorkspaceRoster(IReadOnlyList<AgentWorkspace> workspaces)
    {
        if (workspaces.Count == 0)
            throw new ArgumentException("At least one agent workspace is required.", nameof(workspaces));

        _workspaces = workspaces;
        foreach (var workspace in workspaces)
        {
            // Display already enforces unique ids; Dictionary.Add keeps the
            // invariant here without a second copy of the message.
            _byId.Add(workspace.Id, workspace);
            // P1 has one stream per agent; P2 registers the mic/Others streams here.
            _byStreamId[workspace.StreamId] = workspace;
        }
    }

    /// <summary>The workspaces in roster order.</summary>
    internal IReadOnlyList<AgentWorkspace> All => _workspaces;

    /// <summary>The first entry, always present.</summary>
    internal AgentWorkspace First => _workspaces[0];

    /// <summary>The first entry that has not failed, else the first entry.</summary>
    internal AgentWorkspace FirstHealthy
        => _workspaces.FirstOrDefault(workspace => !workspace.IsFailed) ?? First;

    internal AgentWorkspace? ById(string id) => _byId.GetValueOrDefault(id);

    internal AgentWorkspace? ByStreamId(string streamId) => _byStreamId.GetValueOrDefault(streamId);
}
