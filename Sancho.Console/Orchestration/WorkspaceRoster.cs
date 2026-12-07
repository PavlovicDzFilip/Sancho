namespace Sancho.Console.Orchestration;

/// <summary>
/// Pure lookup over the ordered workspaces: by agent id, by stream id, and the
/// first healthy entry. It owns no selection; selection lives in the display.
/// </summary>
internal sealed class WorkspaceRoster
{
    private readonly List<AgentWorkspace> _workspaces;
    private readonly object _gate = new();
    private readonly Dictionary<string, AgentWorkspace> _byId = new(StringComparer.Ordinal);
    private readonly Dictionary<string, AgentWorkspace> _byStreamId = new(StringComparer.Ordinal);

    internal WorkspaceRoster(IReadOnlyList<AgentWorkspace> workspaces)
    {
        _workspaces = [.. workspaces];
        foreach (var workspace in workspaces)
        {
            _byId.Add(workspace.Id, workspace);
            _byStreamId.Add(workspace.StreamId, workspace);
        }
    }

    /// <summary>The workspaces in roster order.</summary>
    internal IReadOnlyList<AgentWorkspace> All
    {
        get { lock (_gate) return _workspaces.ToArray(); }
    }

    /// <summary>The first entry, or null while the interactive roster is empty.</summary>
    internal AgentWorkspace? First
    {
        get { lock (_gate) return _workspaces.FirstOrDefault(); }
    }

    /// <summary>The first entry that has not failed, else the first entry.</summary>
    internal AgentWorkspace? FirstHealthy
    {
        get
        {
            lock (_gate)
                return _workspaces.FirstOrDefault(workspace => !workspace.IsFailed)
                       ?? _workspaces.FirstOrDefault();
        }
    }

    internal void Add(AgentWorkspace workspace)
    {
        lock (_gate)
        {
            if (_byId.ContainsKey(workspace.Id) || _byStreamId.ContainsKey(workspace.StreamId))
                throw new ArgumentException($"Duplicate workspace or stream id '{workspace.Id}'.", nameof(workspace));

            _byId.Add(workspace.Id, workspace);
            _byStreamId.Add(workspace.StreamId, workspace);
            _workspaces.Add(workspace);
        }
    }

    internal bool Remove(string id)
    {
        lock (_gate)
        {
            if (!_byId.Remove(id, out var workspace))
                return false;

            _byStreamId.Remove(workspace.StreamId);
            _workspaces.Remove(workspace);
            return true;
        }
    }

    internal bool CanAdd(AgentWorkspace workspace)
    {
        lock (_gate)
            return !_byId.ContainsKey(workspace.Id) && !_byStreamId.ContainsKey(workspace.StreamId);
    }

    internal AgentWorkspace? ById(string id)
    {
        lock (_gate) return _byId.GetValueOrDefault(id);
    }

    internal AgentWorkspace? ByStreamId(string streamId)
    {
        lock (_gate) return _byStreamId.GetValueOrDefault(streamId);
    }
}
