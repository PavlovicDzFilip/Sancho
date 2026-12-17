using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Sancho.Audio;
using Sancho.History;
using Sancho.Providers;
using Sancho.Shell;
using Sancho.Speech;
using Sancho.Storage;

namespace Sancho.Agents;

internal sealed class AgentList(
    AgentStore store, SanchoHome home, IEnumerable<IProvider> providers, ShellCommandRunner shell,
    IMainThread mainThread, TimeProvider time, ILogger<AgentList> logger)
{
    private static readonly Input[] InputOrder = [Input.Me, Input.Others];

    private readonly List<IProvider> _providers = [.. providers];
    private readonly List<Agent> _agents = [];
    private readonly Instructions _instructions = new(home);
    private readonly HashSet<Input> _speaking = [];

    public IReadOnlyList<Agent> Agents => _agents;

    public Agent? Selected { get; private set; }

    public int WorkingCount => _agents.Count(agent => agent.IsWorking);

    public bool IsHeard(Input input) => _agents.Any(agent => !agent.IsUnavailable && !agent.IsMuted(input));

    public bool IsSpeaking(Input input) => _speaking.Contains(input);

    public event Action? Changed;

    // The inputs that are speaking and that this Agent hears, Me first.
    public IReadOnlyList<Input> SpeakingFor(Agent? agent)
    {
        if (agent is null || agent.IsUnavailable)
        {
            return [];
        }

        return [.. InputOrder.Where(input => IsSpeaking(input) && !agent.IsMuted(input))];
    }

    // Runs on the UI thread from the Transcriber's SpeechStarted.
    public void OnSpeechStarted(Input input)
    {
        var added = _speaking.Add(input);
        foreach (var agent in _agents)
        {
            agent.OnSpeechStarted(input);
        }

        if (added)
        {
            Changed?.Invoke();
        }
    }

    // Runs on the UI thread from the Transcriber's SpeechEnded; at is the time the speech ended on the audio frames' clock.
    public void OnSpeechEnded(Input input, long at)
    {
        var removed = _speaking.Remove(input);
        foreach (var agent in _agents)
        {
            agent.OnSpeechEnded(input, at);
        }

        if (removed)
        {
            Changed?.Invoke();
        }
    }

    // Gives the Utterance to every available Agent that heard its input for the whole Utterance.
    public void Route(Utterance utterance)
    {
        foreach (var agent in _agents)
        {
            if (!agent.IsUnavailable && agent.HeardThroughout(utterance.Input, utterance.StartedAt, utterance.EndedAt))
            {
                agent.ReceiveUtterance(utterance);
            }
        }
    }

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
        SetSelected(_agents.FirstOrDefault());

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
        SetSelected(agent);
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

        SetSelected(agent);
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

    public void ToggleMuted(Agent agent, Input input)
    {
        if (!_agents.Contains(agent))
        {
            return;
        }

        agent.ToggleMuted(input, time.GetTimestamp());
        Save();
        logger.LogInformation("Agent {Name} {Change} {Input}", agent.Name, agent.IsMuted(input) ? "muted" : "unmuted", input);
        Changed?.Invoke();
        agent.RecheckTurnRule();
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
        agent.ConversationIdChanged -= OnConversationIdChanged;
        _agents.RemoveAt(index);
        if (agent == Selected)
        {
            SetSelected(index < _agents.Count ? _agents[index] : _agents.LastOrDefault());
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

    // What an Agent shows while selected has been seen, so it is marked seen both when it is selected and when it stops being selected.
    private void SetSelected(Agent? agent)
    {
        Selected?.MarkSeen();
        Selected = agent;
        agent?.MarkSeen();
    }

    private Agent NewAgent(
        Guid id, string name, IProvider provider, string directory, PermissionOption permission,
        bool meMuted, bool othersMuted, string? conversationId, string? unavailableReason)
    {
        var agent = new Agent(
            id, name, provider, directory, permission, meMuted, othersMuted, conversationId, unavailableReason,
            new HistoryFile(home.HistoryPath(id)), _instructions, shell, mainThread, time, logger);
        // An Agent made while someone is already speaking should know, so it doesn't think nobody is speaking.
        foreach (var input in _speaking)
        {
            agent.OnSpeechStarted(input);
        }

        agent.Changed += OnAgentChanged;
        agent.ConversationIdChanged += OnConversationIdChanged;
        return agent;
    }

    private void OnAgentChanged() => Changed?.Invoke();

    // Runs from the main loop during a Turn, so a failed save is logged rather than thrown.
    private void OnConversationIdChanged()
    {
        try
        {
            Save();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Could not save {AgentsFile}", home.AgentsFile);
        }
    }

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
