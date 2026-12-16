using Microsoft.Extensions.Logging;
using Sancho.History;
using Sancho.Providers;
using Sancho.Shell;
using Sancho.Storage;

namespace Sancho.Agents;

internal sealed class Agent(
    Guid id, string name, IProvider provider, string directory, PermissionOption permission,
    bool meMuted, bool othersMuted, string? conversationId, string? unavailableReason,
    HistoryFile historyFile, ShellCommandRunner shell, IMainThread mainThread, TimeProvider time, ILogger logger)
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(3);

    private readonly List<HistoryEvent> _history = [];
    private readonly Queue<string> _waitingShellCommands = new();
    private ActiveShellCommand? _running;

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

    public IReadOnlyList<HistoryEvent> History => _history;   // saved events and notices, in the order they were shown
    public string? RunningShellCommand => _running?.Command;
    public IReadOnlyList<string> WaitingShellCommands => [.. _waitingShellCommands];

    public event Action? Changed;

    public AgentRecord ToRecord() => new(Id, Name, Provider.Id, Directory, Permission.Id, MeMuted, OthersMuted, ConversationId);

    public IReadOnlyList<HistoryLine> HistoryLines() =>
        HistoryView.Lines(_history, _running?.Command, _running?.Output, _waitingShellCommands);

    public void LoadHistory()
    {
        try
        {
            _history.AddRange(historyFile.Load(time.GetUtcNow()));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Could not load the history of agent {Name}", Name);
            _history.Add(new Notice(time.GetUtcNow(), $"Could not load History: {exception.Message}", IsError: true));
        }
    }

    public bool SendTypedLine(string line)
    {
        if (IsUnavailable)
        {
            return false;
        }

        var text = line.Trim();
        if (text.StartsWith('!'))
        {
            var command = text[1..].Trim();
            if (command.Length > 0)
            {
                RunShellCommand(command);
            }

            return true;
        }

        if (text.StartsWith('/'))
        {
            ShowNotice("Slash commands aren't supported.", isError: false);
            return true;
        }

        // Typed Messages come with ticket 04.
        return false;
    }

    public void Stop()
    {
        // Ticket 04 stops the Turn here too.
        _running?.Stopping.Cancel();
    }

    public void Close()
    {
        _waitingShellCommands.Clear();
        if (_running is not { } running)
        {
            return;
        }

        // At quit the main loop has ended, so the posted Finish would never run; the result is recorded here instead.
        // Clearing _running first also makes that Finish do nothing, so only one of them records the result.
        _running = null;
        running.Stopping.Cancel();
        var ended = running.Task.ContinueWith(_ => { }, TaskScheduler.Default).Wait(CloseTimeout);
        if (ended)
        {
            RecordResult(running);
        }
        else
        {
            logger.LogWarning("Shell command {Command} of agent {Name} did not stop within {Timeout}", running.Command, Name, CloseTimeout);
        }
    }

    private void RunShellCommand(string command)
    {
        if (_running is not null)
        {
            _waitingShellCommands.Enqueue(command);
            Changed?.Invoke();
            return;
        }

        Start(command);
    }

    private void Start(string command)
    {
        var running = new ActiveShellCommand(command, time.GetUtcNow());
        _running = running;
        // On the thread pool: the UI thread has Terminal.Gui's SynchronizationContext, and Close waits for this task on the UI thread,
        // so a continuation queued back to that thread would never run.
        running.Task = Task.Run(() => shell.RunAsync(
            command, Directory, line => mainThread.Post(() => OnOutputLine(running, line)), running.Stopping.Token));
        running.Task.ContinueWith(_ => mainThread.Post(() => Finish(running)), TaskScheduler.Default);
        Changed?.Invoke();
    }

    private void OnOutputLine(ActiveShellCommand running, string line)
    {
        if (_running != running)
        {
            return;
        }

        running.Output.Add(line);
        Changed?.Invoke();
    }

    private void Finish(ActiveShellCommand running)
    {
        if (_running != running)
        {
            return;
        }

        _running = null;
        RecordResult(running);
        if (_waitingShellCommands.Count > 0)
        {
            Start(_waitingShellCommands.Dequeue());
        }

        Changed?.Invoke();
    }

    private void RecordResult(ActiveShellCommand running)
    {
        if (running.Task.IsCompletedSuccessfully)
        {
            var result = running.Task.Result;
            Record(new ShellCommandRan(running.StartedAt, running.Command, result.Output, result.ExitCode, result.LinesCut));
        }
        else
        {
            var message = running.Task.Exception?.GetBaseException().Message ?? "it was stopped";
            ShowNotice($"Could not run {running.Command}: {message}", isError: true);
        }

        running.Stopping.Dispose();
    }

    private void Record(HistoryEvent historyEvent)
    {
        _history.Add(historyEvent);
        try
        {
            historyFile.Append(historyEvent);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Could not save the history of agent {Name}", Name);
            _history.Add(new Notice(time.GetUtcNow(), $"Could not save History: {exception.Message}", IsError: true));
        }

        Changed?.Invoke();
    }

    private void ShowNotice(string text, bool isError)
    {
        _history.Add(new Notice(time.GetUtcNow(), text, isError));
        Changed?.Invoke();
    }

    // Named apart from the RunningShellCommand property, which C# doesn't allow to share a name with a nested type.
    private sealed class ActiveShellCommand(string command, DateTimeOffset startedAt)
    {
        public string Command => command;

        public DateTimeOffset StartedAt => startedAt;

        public List<string> Output { get; } = [];

        public CancellationTokenSource Stopping { get; } = new();

        public Task<ShellCommandResult> Task { get; set; } = System.Threading.Tasks.Task.FromResult(new ShellCommandResult("", 0, null));
    }
}
