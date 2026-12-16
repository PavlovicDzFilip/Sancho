using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Sancho.History;
using Sancho.Providers;
using Sancho.Shell;
using Sancho.Storage;

namespace Sancho.Agents;

internal sealed class AgentList(
    AgentStore store, SanchoHome home, IEnumerable<IProvider> providers, ShellCommandRunner shell,
    IMainThread mainThread, TimeProvider time, ILogger<AgentList> logger)
{
    private readonly List<IProvider> _providers = [.. providers];
    private readonly List<Agent> _agents = [];

    public IReadOnlyList<Agent> Agents => _agents;

    public Agent? Selected { get; private set; }

    public event Action? Changed;

    public void Load()
    {
        var installed = new Dictionary<IProvider, bool>();
        var loaded = new List<Agent>();
        foreach (var record in store.Load())
        {
            var provider = FindProvider(record);
            var permission = FindPermission(record, provider);
            var reason = UnavailableReasonFor(record, provider, installed);
            loaded.Add(NewAgent(
                record.Id, record.Name, provider, record.Directory, permission,
                record.MeMuted, record.OthersMuted, record.ConversationId, reason));
        }

        _agents.Clear();
        _agents.AddRange(loaded);
        Selected = _agents.FirstOrDefault();

        foreach (var agent in _agents)
        {
            // Unavailable Agents too: their unfinished Turns are closed as well.
            agent.LoadHistory();
            if (agent.IsUnavailable)
            {
                logger.LogWarning("Agent {Name} is unavailable: {Reason}", agent.Name, agent.UnavailableReason);
            }
        }

        logger.LogInformation("Loaded {Count} agents", _agents.Count);
        Changed?.Invoke();
    }

    public Agent Create(IProvider provider, string directory, PermissionOption permission)
    {
        var agent = NewAgent(
            Guid.NewGuid(), UniqueName(NameForFolder(directory)), provider, directory, permission,
            meMuted: false, othersMuted: true, conversationId: null, unavailableReason: null);
        _agents.Add(agent);
        Selected = agent;
        Save();
        logger.LogInformation("Created agent {Name} for {Provider} in {Directory}", agent.Name, provider.Name, directory);
        Changed?.Invoke();
        return agent;
    }

    public void Select(Agent agent)
    {
        if (agent == Selected || !_agents.Contains(agent))
        {
            return;
        }

        Selected = agent;
        Changed?.Invoke();
    }

    public void SelectPrevious()
    {
        var index = SelectedIndex;
        if (index > 0)
        {
            Select(_agents[index - 1]);
        }
    }

    public void SelectNext()
    {
        var index = SelectedIndex;
        if (index >= 0 && index < _agents.Count - 1)
        {
            Select(_agents[index + 1]);
        }
    }

    public bool TryRename(Agent agent, string name, [NotNullWhen(false)] out string? error)
    {
        var trimmed = name.Trim();
        if (trimmed.Length == 0)
        {
            error = "Enter a name.";
            return false;
        }

        if (IsNameTaken(trimmed, except: agent))
        {
            error = $"Another agent is already named {trimmed}.";
            return false;
        }

        var previous = agent.Name;
        agent.Name = trimmed;
        Save();
        logger.LogInformation("Renamed agent {PreviousName} to {Name}", previous, trimmed);
        Changed?.Invoke();
        error = null;
        return true;
    }

    public void Delete(Agent agent)
    {
        var index = _agents.IndexOf(agent);
        if (index < 0)
        {
            return;
        }

        agent.Close();
        agent.Changed -= OnAgentChanged;
        _agents.RemoveAt(index);
        if (agent == Selected)
        {
            Selected = index < _agents.Count ? _agents[index] : _agents.LastOrDefault();
        }

        Save();
        DeleteHistory(agent);
        logger.LogInformation("Deleted agent {Name}", agent.Name);
        Changed?.Invoke();
    }

    public void Save() => store.Save(_agents.Select(agent => agent.ToRecord()).ToList());

    public void CloseAll()
    {
        foreach (var agent in _agents)
        {
            agent.Close();
        }
    }

    private int SelectedIndex => Selected is { } selected ? _agents.IndexOf(selected) : -1;

    private Agent NewAgent(
        Guid id, string name, IProvider provider, string directory, PermissionOption permission,
        bool meMuted, bool othersMuted, string? conversationId, string? unavailableReason)
    {
        var agent = new Agent(
            id, name, provider, directory, permission, meMuted, othersMuted, conversationId, unavailableReason,
            new HistoryFile(home.HistoryPath(id)), shell, mainThread, time, logger);
        agent.Changed += OnAgentChanged;
        return agent;
    }

    private void OnAgentChanged() => Changed?.Invoke();

    private IProvider FindProvider(AgentRecord record) =>
        _providers.FirstOrDefault(provider => provider.Id == record.Provider)
        ?? throw new InvalidDataException($"Agent {record.Name} has an unknown provider '{record.Provider}'.");

    private static PermissionOption FindPermission(AgentRecord record, IProvider provider) =>
        provider.PermissionOptions.FirstOrDefault(option => option.Id == record.Permission)
        ?? throw new InvalidDataException($"Agent {record.Name} has an unknown permission '{record.Permission}' for {provider.Name}.");

    private static string? UnavailableReasonFor(AgentRecord record, IProvider provider, Dictionary<IProvider, bool> installed)
    {
        if (!Directory.Exists(record.Directory))
        {
            return $"Directory not found: {record.Directory}";
        }

        if (!installed.TryGetValue(provider, out var isInstalled))
        {
            isInstalled = provider.IsInstalled();
            installed[provider] = isInstalled;
        }

        return isInstalled ? null : $"{provider.Name} is not installed";
    }

    private static string NameForFolder(string directory)
    {
        var name = Path.GetFileName(Path.TrimEndingDirectorySeparator(directory));
        return name.Length > 0 ? name : directory;
    }

    private string UniqueName(string name)
    {
        var unique = name;
        for (var number = 2; IsNameTaken(unique); number++)
        {
            unique = $"{name} {number}";
        }

        return unique;
    }

    private bool IsNameTaken(string name, Agent? except = null) =>
        _agents.Any(agent => agent != except && string.Equals(agent.Name, name, StringComparison.OrdinalIgnoreCase));

    private void DeleteHistory(Agent agent)
    {
        var path = home.HistoryPath(agent.Id);
        if (!File.Exists(path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Could not delete the history of agent {Name}", agent.Name);
        }
    }
}
