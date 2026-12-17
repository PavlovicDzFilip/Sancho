using Microsoft.Extensions.Logging;
using Sancho.Audio;
using Sancho.History;
using Sancho.Providers;
using Sancho.Shell;
using Sancho.Speech;
using Sancho.Storage;

namespace Sancho.Agents;

internal sealed class Agent(
    Guid id, string name, IProvider provider, string directory, PermissionOption permission,
    bool meMuted, bool othersMuted, string? conversationId, string? unavailableReason,
    HistoryFile historyFile, Instructions instructions, ShellCommandRunner shell, IMainThread mainThread, TimeProvider time, ILogger logger)
{
    private static readonly TimeSpan CloseTimeout = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan QuietDelay = TimeSpan.FromSeconds(4);
    private static readonly Input[] Inputs = [Input.Me, Input.Others];

    private readonly List<HistoryEvent> _history = [];
    private readonly List<QueueEntry> _queue = [];
    private readonly HashSet<Input> _speaking = [];
    private readonly Dictionary<Input, long> _lastSpokeAt = new();
    private readonly Dictionary<Input, List<(long At, bool Muted)>> _muteToggles = new()
    {
        [Input.Me] = [],
        [Input.Others] = [],
    };
    private readonly Dictionary<Input, bool> _initialMuted = new()
    {
        [Input.Me] = meMuted,
        [Input.Others] = othersMuted,
    };
    private readonly Queue<string> _waitingShellCommands = new();
    private IConversation? _conversation;
    private ActiveTurn? _turn;
    private ActiveShellCommand? _running;
    private ITimer? _quietTimer;

    public Guid Id { get; } = id;
    public string Name { get; set; } = name;
    public IProvider Provider { get; } = provider;
    public string Directory { get; } = directory;
    public PermissionOption Permission { get; } = permission;
    public bool MeMuted { get; private set; } = meMuted;
    public bool OthersMuted { get; private set; } = othersMuted;
    public bool InMeetingMode => !OthersMuted;
    public string? ConversationId { get; private set; } = conversationId;
    public string? UnavailableReason { get; } = unavailableReason;
    public bool IsUnavailable => UnavailableReason is not null;

    public IReadOnlyList<HistoryEvent> History => _history;   // saved events and notices, in the order they were shown
    public IReadOnlyList<Message> Queue => [.. _queue.Select(entry => entry.Message)];
    public bool IsWorking => _turn is not null;
    public TimeSpan? WorkingFor => _turn is { } turn ? time.GetElapsedTime(turn.StartedAt) : null;
    public bool HasUnseenOutput { get; private set; }
    public string? RunningShellCommand => _running?.Command;
    public IReadOnlyList<string> WaitingShellCommands => [.. _waitingShellCommands];

    public event Action? Changed;
    public event Action? ConversationIdChanged;

    public AgentRecord ToRecord() => new(Id, Name, Provider.Id, Directory, Permission.Id, MeMuted, OthersMuted, ConversationId);

    public bool IsMuted(Input input) => input == Input.Me ? MeMuted : OthersMuted;

    // Only flips the flag: AgentList saves the change and raises Changed. The time of the toggle is kept for HeardThroughout.
    public void ToggleMuted(Input input, long at)
    {
        if (input == Input.Me)
        {
            MeMuted = !MeMuted;
        }
        else
        {
            OthersMuted = !OthersMuted;
        }

        _muteToggles[input].Add((at, IsMuted(input)));
    }

    // False when the input was toggled at any time from start to end, or was Muted at end.
    public bool HeardThroughout(Input input, long start, long end)
    {
        var muted = _initialMuted[input];
        var lastAt = long.MinValue;
        foreach (var (at, state) in _muteToggles[input])
        {
            if (at >= start && at <= end)
            {
                return false;
            }

            if (at <= end && at >= lastAt)
            {
                muted = state;
                lastAt = at;
            }
        }

        return !muted;
    }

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

        if (text.Length == 0)
        {
            return false;
        }

        AddToQueue(new QueueEntry(time.GetTimestamp(), new Message(MessageLabel.Typed, text)));
        Changed?.Invoke();
        StartTurnIfReady();
        return true;
    }

    // Records an Utterance for an Agent that heard its input throughout. The Queue is ordered by start time; equal times keep arrival order.
    public void ReceiveUtterance(Utterance utterance)
    {
        if (IsUnavailable)
        {
            return;
        }

        var label = utterance.Input == Input.Me ? MessageLabel.Me : MessageLabel.Others;
        AddToQueue(new QueueEntry(utterance.StartedAt, new Message(label, utterance.Text)));
        Changed?.Invoke();
        StartTurnIfReady();
    }

    public void Stop()
    {
        _turn?.Stopping.Cancel();
        _running?.Stopping.Cancel();
    }

    public void ClearQueue()
    {
        if (_queue.Count == 0)
        {
            return;
        }

        _queue.Clear();
        Changed?.Invoke();
    }

    public void MarkSeen() => HasUnseenOutput = false;

    // Runs on the UI thread from the Transcriber's SpeechStarted.
    public void OnSpeechStarted(Input input)
    {
        _speaking.Add(input);
        StartTurnIfReady();
    }

    // Runs on the UI thread from the Transcriber's SpeechEnded; at is the time the speech ended on the audio frames' clock.
    public void OnSpeechEnded(Input input, long at)
    {
        _speaking.Remove(input);
        _lastSpokeAt[input] = at;
        StartTurnIfReady();
    }

    // A mute change can make the Turn rule true or false, so AgentList calls this after ToggleMuted.
    public void RecheckTurnRule() => StartTurnIfReady();

    public void Close()
    {
        _quietTimer?.Dispose();
        _quietTimer = null;
        _queue.Clear();
        if (_turn is { } turn)
        {
            // At quit the main loop has ended, so the Turn's own end would never arrive; it is recorded here instead.
            // Clearing _turn first also makes the Turn's later events and FinishTurn do nothing.
            _turn = null;
            turn.Stopping.Cancel();
            if (!turn.Ended)
            {
                Record(new TurnEnded(time.GetUtcNow(), TurnOutcome.Interrupted, null));
            }
        }

        // Kills the Provider's process tree at once, where stopping a Turn may wait up to 3 seconds for it.
        _conversation?.Dispose();
        _conversation = null;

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

        HasUnseenOutput = true;
        Changed?.Invoke();
    }

    private void ShowNotice(string text, bool isError)
    {
        _history.Add(new Notice(time.GetUtcNow(), text, isError));
        HasUnseenOutput = true;
        Changed?.Invoke();
    }

    // The Turn rule, checked whenever something changes, including right after a Turn ends.
    private void StartTurnIfReady()
    {
        _quietTimer?.Dispose();
        _quietTimer = null;

        if (IsUnavailable || _turn is not null || _queue.Count == 0)
        {
            return;
        }

        if (_queue.Any(entry => entry.Message.Label == MessageLabel.Typed))
        {
            StartTurn();
            return;
        }

        if (HeardQuietly())
        {
            StartTurn();
            return;
        }

        // While a heard input is speaking, its SpeechEnded re-checks the rule; there is no moment to wait for yet.
        if (Inputs.Any(input => !IsMuted(input) && _speaking.Contains(input)))
        {
            return;
        }

        TimeSpan? remaining = null;
        foreach (var input in Inputs)
        {
            if (IsMuted(input) || !_lastSpokeAt.TryGetValue(input, out var lastAt))
            {
                continue;
            }

            var left = QuietDelay - time.GetElapsedTime(lastAt);
            if (left > TimeSpan.Zero && (remaining is null || left < remaining))
            {
                remaining = left;
            }
        }

        if (remaining is not { } delay)
        {
            return;
        }

        // The callback runs on a thread-pool thread with TimeProvider.System, so it only posts back to the UI thread.
        _quietTimer = time.CreateTimer(_ => mainThread.Post(StartTurnIfReady), null, delay, Timeout.InfiniteTimeSpan);
    }

    // True when every input the Agent hears is not mid-Utterance and has been quiet for QuietDelay. Muted inputs don't count.
    private bool HeardQuietly()
    {
        foreach (var input in Inputs)
        {
            if (IsMuted(input))
            {
                continue;
            }

            if (_speaking.Contains(input))
            {
                return false;
            }

            if (_lastSpokeAt.TryGetValue(input, out var lastAt) && time.GetElapsedTime(lastAt) < QuietDelay)
            {
                return false;
            }
        }

        return true;
    }

    private void AddToQueue(QueueEntry entry)
    {
        var index = _queue.FindIndex(queued => queued.StartedAt > entry.StartedAt);
        if (index < 0)
        {
            _queue.Add(entry);
        }
        else
        {
            _queue.Insert(index, entry);
        }
    }

    private void StartTurn()
    {
        var messages = _queue.Select(entry => entry.Message).ToList();
        _queue.Clear();
        var isNewConversation = ConversationId is null;
        IConversation conversation;
        try
        {
            conversation = _conversation ??= Provider.Open(Directory, Permission, ConversationId);
        }
        catch (NotSupportedException exception)
        {
            logger.LogWarning(exception, "Could not open the conversation of agent {Name}", Name);
            Record(new TurnStarted(time.GetUtcNow(), messages));
            Record(new TurnEnded(time.GetUtcNow(), TurnOutcome.Failed, exception.Message));
            return;
        }

        // _turn is set before anything is recorded, so every Changed raised for this Turn sees the Agent working.
        var turn = new ActiveTurn(conversation, time.GetTimestamp());
        _turn = turn;
        SyncConversationId(conversation);
        Record(new TurnStarted(time.GetUtcNow(), messages));
        var text = TurnText(messages, isNewConversation ? ReadInstructions() : null);
        logger.LogInformation("Agent {Name} started a turn", Name);

        // On the thread pool: the UI thread has Terminal.Gui's SynchronizationContext, and Close may block it at quit.
        turn.Task = Task.Run(async () =>
        {
            await foreach (var turnEvent in conversation.RunTurn(text, turn.Stopping.Token).ConfigureAwait(false))
            {
                mainThread.Post(() => OnTurnEvent(turn, turnEvent));
            }
        });
        turn.Task.ContinueWith(_ => mainThread.Post(() => FinishTurn(turn)), TaskScheduler.Default);
    }

    private static string TurnText(IReadOnlyList<Message> messages, string? instructions)
    {
        var lines = string.Join('\n', messages.Select(message => message.LabelledText));
        return instructions is null ? lines : $"<sancho-instructions>\n{instructions.ReplaceLineEndings("\n").Trim()}\n</sancho-instructions>\n\n{lines}";
    }

    private string ReadInstructions()
    {
        try
        {
            return instructions.Read();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(exception, "Could not read the Instructions, so agent {Name} gets the default ones", Name);
            return Instructions.Default;
        }
    }

    private void OnTurnEvent(ActiveTurn turn, HistoryEvent turnEvent)
    {
        if (_turn != turn || turn.Ended)
        {
            return;
        }

        if (turnEvent is TurnEnded ended)
        {
            turn.Ended = true;
            logger.LogInformation("The turn of agent {Name} ended {Outcome} {Error}", Name, ended.Outcome, ended.Error);
        }

        // Codex and Cursor Agent name the Conversation during the Turn, so the ID is checked before every event.
        SyncConversationId(turn.Conversation);
        Record(turnEvent);
    }

    private void FinishTurn(ActiveTurn turn)
    {
        if (_turn != turn)
        {
            return;
        }

        SyncConversationId(turn.Conversation);
        if (!turn.Ended)
        {
            // The Provider's events ended without a TurnEnded, or it threw.
            logger.LogWarning(turn.Task.Exception, "The turn of agent {Name} ended without a result", Name);
            var outcome = turn.Stopping.IsCancellationRequested ? TurnOutcome.Interrupted : TurnOutcome.Failed;
            Record(new TurnEnded(time.GetUtcNow(), outcome, turn.Task.Exception?.GetBaseException().Message ?? "The turn ended without a result."));
        }

        turn.Stopping.Dispose();
        _turn = null;
        if (!turn.Conversation.CanResume)
        {
            ForgetConversation();
        }

        StartTurnIfReady();
        Changed?.Invoke();
    }

    // The next Turn starts a new Conversation, with the Instructions first.
    private void ForgetConversation()
    {
        _conversation?.Dispose();
        _conversation = null;
        if (ConversationId is null)
        {
            return;
        }

        logger.LogInformation("Agent {Name} can't resume conversation {ConversationId}", Name, ConversationId);
        ConversationId = null;
        ConversationIdChanged?.Invoke();
    }

    private void SyncConversationId(IConversation conversation)
    {
        if (conversation.Id is not { } id || id == ConversationId)
        {
            return;
        }

        ConversationId = id;
        Record(new ConversationStarted(time.GetUtcNow(), id));
        ConversationIdChanged?.Invoke();
    }

    private sealed record QueueEntry(long StartedAt, Message Message);

    // Named apart from the RunningShellCommand property, which C# doesn't allow to share a name with a nested type.
    private sealed class ActiveShellCommand(string command, DateTimeOffset startedAt)
    {
        public string Command => command;

        public DateTimeOffset StartedAt => startedAt;

        public List<string> Output { get; } = [];

        public CancellationTokenSource Stopping { get; } = new();

        public Task<ShellCommandResult> Task { get; set; } = System.Threading.Tasks.Task.FromResult(new ShellCommandResult("", 0, null));
    }

    private sealed class ActiveTurn(IConversation conversation, long startedAt)
    {
        public IConversation Conversation => conversation;

        // A TimeProvider timestamp, for WorkingFor.
        public long StartedAt => startedAt;

        public CancellationTokenSource Stopping { get; } = new();

        public Task Task { get; set; } = System.Threading.Tasks.Task.CompletedTask;

        public bool Ended { get; set; }
    }
}
