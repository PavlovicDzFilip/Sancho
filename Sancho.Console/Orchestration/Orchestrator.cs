using System.Diagnostics;
using System.Threading.Channels;
using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Config;
using Sancho.Console.Input;
using Sancho.Console.Transcription;

namespace Sancho.Console.Orchestration;

internal enum InterruptSource
{
    Key,
    Signal
}

internal enum InterruptOutcome
{
    Continue,


    Quit,


    ForceTerminate
}

public sealed class Orchestrator
{
    private const int BufferedAudioSeconds = 30;
    private const int AudioChunkMilliseconds = 100;

    private readonly WorkspaceRoster _roster;
    private readonly AudioSourceFactory _audioSourceFactory;
    private readonly LocalTranscriptionService _transcriptionService;
    private readonly Display _display;
    private readonly AudioLevelMonitor _micMonitor;
    private readonly ILogger<Orchestrator> _logger;
    private readonly Func<int, string?, string, (AgentWorkspace Workspace, AgentRosterEntry Entry)>? _createWorkspace;

    private readonly Func<int, AgentCreationChoice, (AgentWorkspace Workspace, AgentRosterEntry Entry)>?
        _createConfiguredWorkspace;

    private readonly Func<AgentWorkspace, AgentService.SessionSummary, AgentWorkspace>? _createCodexChildWorkspace;
    private readonly Action<IReadOnlyList<AgentRosterEntry>>? _persistRoster;
    private readonly IReadOnlyList<string> _installedBackends;
    private readonly string? _defaultBackend;
    private readonly string _launchDirectory;
    private readonly Func<string, bool>? _pickerDirectoryExists;
    private readonly Func<string, string[]>? _pickerGetDirectories;
    private readonly List<AgentRosterEntry> _rosterEntries;
    private readonly ConcurrentDictionary<string, (CancellationTokenSource Lifetime, Task Task)> _agentRuns = [];
    private readonly ConcurrentDictionary<string, (CancellationTokenSource Lifetime, Task Task)> _laneRuns = [];
    private readonly Dictionary<string, Action> _workspaceStreamUnregister = [];
    private readonly Dictionary<string, Action> _workspaceOthersUnregister = [];
    private readonly ConcurrentDictionary<(string ParentId, string ThreadId), byte> _dismissedCodexChildren = [];
    private readonly ConcurrentDictionary<(string ParentId, string ParentThreadId), byte> _closedCodexParents = [];
    private readonly Lock _codexChildGate = new();
    private readonly SemaphoreSlim _loopbackLifecycleGate = new(1, 1);
    private StreamFanOut? _micFanOut;
    private StreamFanOut? _othersFanOut;
    private ChannelWriter<(string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)>? _streamWriter;
    private ChannelReader<(string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)>? _streamReader;
    private ConcurrentDictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics>? _streamMetrics;
    private CancellationTokenSource? _activeCts;
    private CancellationTokenSource? _captureCts;
    private bool _transcriptionConnected;
    private LoopbackCaptureSession? _loopbackSession;
    private AgentCreationDialog? _agentCreationDialog;
    private SessionRenameDialog? _sessionRenameDialog;


    private readonly KeyboardInput _keyboard;


    private readonly Lock _quitArmGate = new();
    private QuitArm? _quitArm;
    private int _quitRequested;
    private CancellationTokenSource? _runCts;


    internal Func<long> Clock { get; set; } = () => Environment.TickCount64;


    internal const long QuitWindowMilliseconds = 2000;

    internal Orchestrator(
        AudioSourceFactory audioSourceFactory,
        LocalTranscriptionService transcriptionService,
        IReadOnlyList<AgentWorkspace> workspaces,
        Display display,
        AudioLevelMonitor micMonitor,
        ILogger<Orchestrator> logger,
        IReadOnlyList<AgentRosterEntry>? rosterEntries = null,
        Func<int, string?, string, (AgentWorkspace Workspace, AgentRosterEntry Entry)>? createWorkspace = null,
        Action<IReadOnlyList<AgentRosterEntry>>? persistRoster = null,
        KeyboardInput? keyboard = null,
        IReadOnlyList<string>? installedBackends = null,
        string? defaultBackend = null,
        string? launchDirectory = null,
        Func<string, bool>? pickerDirectoryExists = null,
        Func<string, string[]>? pickerGetDirectories = null,
        Func<int, AgentCreationChoice, (AgentWorkspace Workspace, AgentRosterEntry Entry)>? createConfiguredWorkspace =
            null,
        Func<AgentWorkspace, AgentService.SessionSummary, AgentWorkspace>? createCodexChildWorkspace = null)
    {
        _audioSourceFactory = audioSourceFactory;
        _transcriptionService = transcriptionService;
        _roster = new WorkspaceRoster(workspaces);
        _display = display;
        _micMonitor = micMonitor;
        _logger = logger;
        _rosterEntries = [.. rosterEntries ?? []];
        _createWorkspace = createWorkspace;
        _createConfiguredWorkspace = createConfiguredWorkspace;
        _createCodexChildWorkspace = createCodexChildWorkspace;
        _persistRoster = persistRoster;
        _installedBackends = installedBackends ?? [];
        _defaultBackend = defaultBackend;
        _launchDirectory = launchDirectory ?? Directory.GetCurrentDirectory();
        _pickerDirectoryExists = pickerDirectoryExists;
        _pickerGetDirectories = pickerGetDirectories;
        _keyboard = keyboard ?? new KeyboardInput();

        foreach (var workspace in workspaces)
        {
            var workspaceId = workspace.Id;
            workspace.TurnEnded += () => OnWorkspaceTurnEnded(workspaceId);
            workspace.TurnCompleted += () => OnWorkspaceTurnCompleted(workspaceId);
        }
    }


    internal AgentWorkspace SelectedWorkspace
        => WorkspaceFor(_display.SelectedAgentId)
           ?? throw new InvalidOperationException("No agent workspace is selected.");

    private AgentWorkspace? WorkspaceFor(string id) => _roster.ById(id) ?? _roster.First;


    internal IReadOnlyList<AgentWorkspace> Workspaces => _roster.All;

    internal ChannelReader<(string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)>
        RuntimeStreamsForTests
        => _streamReader ?? throw new InvalidOperationException("Runtime streams are not initialized.");

    internal int RuntimeStreamCountForTests => _streamMetrics?.Count ?? 0;

    internal void CompleteRuntimeRegistrationsForTests() => _streamWriter?.TryComplete();

    internal void StartRuntimeWorkspaceForTests(AgentWorkspace workspace)
    {
        if (_activeCts is null || _streamMetrics is null || _micFanOut is null || _othersFanOut is null)
            throw new InvalidOperationException("Runtime workspace tests are not initialized.");

        _workspaceStreamUnregister[workspace.Id] = RegisterWorkspaceStreams(
            workspace, initialStreams: null, _streamMetrics, _micFanOut);
        StartWorkspace(workspace, _activeCts.Token);
    }

    internal void PrepareRuntimeAgentTestSeam(CancellationTokenSource runLifetime)
    {
        _micFanOut = new StreamFanOut();
        _othersFanOut = new StreamFanOut();
        _streamMetrics = new ConcurrentDictionary<
            (string AgentId, bool FromMic), TranscriptionStreamMetrics>();
        var streams = Channel.CreateUnbounded<(
            string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)>();
        _streamReader = streams.Reader;
        _streamWriter = streams.Writer;
        _activeCts = runLifetime;
        _captureCts = runLifetime;
        _agentRuns.Clear();
        _laneRuns.Clear();
    }

    internal async Task StopRuntimeAgentTestSeamAsync()
    {
        if (_activeCts is { } active)
            await active.CancelAsync();
        _streamWriter?.TryComplete();
        _micFanOut?.Complete();
        _othersFanOut?.Complete();
        foreach (var workspace in _roster.All)
        {
            workspace.LocalLane.Stop();
            workspace.LocalLane.Complete();
        }

        await Task.WhenAll(
            _agentRuns.Values.Select(run => run.Task).Concat(_laneRuns.Values.Select(run => run.Task)));
        foreach (var run in _agentRuns.Values.Concat(_laneRuns.Values))
            run.Lifetime.Dispose();
        foreach (var workspace in _roster.All)
            workspace.Dispose();
        _activeCts = null;
        _captureCts = null;
    }


    internal AudioLevelMonitor OthersMonitor
        => _roster.First?.OthersMonitor ?? throw new InvalidOperationException("No agent workspace exists.");


    internal StreamMute MicMute
        => _roster.First?.MicMute ?? throw new InvalidOperationException("No agent workspace exists.");


    internal StreamMute OthersMute
        => _roster.First?.OthersMute ?? throw new InvalidOperationException("No agent workspace exists.");


    internal AgentInputQueue InputQueue => SelectedWorkspace.InputQueue;


    internal AgentWorkspace Workspace => SelectedWorkspace;


    internal IAudioSource CreateAudioSource() => _audioSourceFactory.CreateCapture();

    public async Task RunAsync(CancellationToken ct)
    {
        if (_roster.FirstHealthy is { } firstWorkspace)
            _display.SelectAgent(firstWorkspace.Id);

        var audioSource = CreateAudioSource();
        using var audioSourceOwnership = audioSource as IDisposable;

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        _runCts = cts;
        var channel = Channel.CreateBounded<byte[]>(new BoundedChannelOptions(
            BufferedAudioSeconds * 1000 / AudioChunkMilliseconds)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleWriter = true,
            SingleReader = true
        });


        using var captureCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token);


        var active = _roster.All.Where(workspace => !workspace.IsFailed).ToArray();
        foreach (var workspace in active)
            workspace.SetInputAvailable(_keyboard.IsAvailable);
        _display.Start(WorkspaceHelp.Compose(_keyboard.IsAvailable));

        if (_display.ShowRoster && _keyboard.IsAvailable && !_display.HasAgents)
            OpenAgentCreationDialog();

        foreach (var workspace in active)
        {
            workspace.AppendLine("🎤 Live transcription + assistant started.");

            if (workspace.Agent is { ContinueSession: true })
                workspace.PrintContinuedSession();


            workspace.ClearTranscript();
            workspace.SetStatus(_transcriptionConnected
                    ? "transcription: connected"
                    : "transcription: connecting…",
                _transcriptionConnected ? Display.HistoryColor.Ok : Display.HistoryColor.Warn);
            workspace.SetHint(workspace.IdleHint, Display.HistoryColor.Dim);
            workspace.UpdateTranscript();
        }


        var mutedCards = AlsaMixerCheck.FindMutedCaptureControls(_logger);
        if (mutedCards.Count > 0 && _roster.FirstHealthy is { } warningWorkspace)
        {
            var cardHint = mutedCards[0].Replace("card ", "-c ");
            warningWorkspace.AppendLine(
                $"⚠ Microphone appears muted ({string.Join(", ", mutedCards)}) — unmute with: amixer {cardHint} sset Capture cap",
                Display.HistoryColor.Warn);
        }


        var micFanOut = _micFanOut = new StreamFanOut();
        _othersFanOut = new StreamFanOut();
        var streams = new List<(string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)>();
        var streamMetrics = _streamMetrics = new ConcurrentDictionary<
            (string AgentId, bool FromMic), TranscriptionStreamMetrics>();
        var streamRegistrations = Channel.CreateUnbounded<(
            string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)>();
        _streamWriter = streamRegistrations.Writer;
        _streamReader = streamRegistrations.Reader;
        foreach (var workspace in active)
        {
            _workspaceStreamUnregister[workspace.Id] = RegisterWorkspaceStreams(
                workspace, streams, streamMetrics, micFanOut);
        }

        await _loopbackLifecycleGate.WaitAsync(cts.Token).ConfigureAwait(false);
        try
        {
            var requestedOthers = active.Where(workspace => workspace.SubscribesToOthers).ToArray();
            if (requestedOthers.Length > 0)
            {
                try
                {
                    var session = await EnsureLoopbackSessionAsync(cts.Token).ConfigureAwait(false);
                    foreach (var workspace in requestedOthers)
                    {
                        RegisterOthersStreamUnderGate(workspace, session, streamMetrics);
                        workspace.AppendLine("🎤 Me + 🔊 Others — meeting mode, lines labeled Me/Others.");
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    foreach (var workspace in requestedOthers)
                    {
                        if (_workspaceOthersUnregister.Remove(workspace.Id, out var unregister))
                            unregister();
                        workspace.SetOthersSubscription(false);
                        workspace.AppendLine($"System audio capture unavailable: {ex.Message}",
                            Display.HistoryColor.Warn);
                    }

                    await ReconcileLoopbackSessionUnderGateAsync().ConfigureAwait(false);
                }
            }
        }
        finally
        {
            _loopbackLifecycleGate.Release();
        }

        foreach (var stream in streams)
            streamRegistrations.Writer.TryWrite(stream);


        var captureTask = audioSource.CaptureAsync(
            new LevelTrackedWriter(channel.Writer, _micMonitor), captureCts.Token);
        var micFanOutTask = PumpFanOutAsync(channel.Reader, micFanOut, captureCts.Token);

        _activeCts = cts;
        _captureCts = captureCts;


        _agentRuns.Clear();
        _laneRuns.Clear();
        if (_display.ShowRoster)
        {
            foreach (var workspace in active)
            {
                if (workspace.Descriptor.ParentId is null && workspace.Agent is CodexAgentService codex)
                    DiscoverCodexChildren(workspace, codex);
            }
        }

        foreach (var workspace in active)
            StartWorkspace(workspace, cts.Token);


        var transcribeTask = RunMultiTranscriptionLoopAsync(
            streamRegistrations.Reader, streamMetrics, captureCts, CancellationToken.None);

        var micTask = MonitorMicAsync(cts.Token);

        void OnCancelKeyPress(object? sender, ConsoleCancelEventArgs e)
        {
            e.Cancel = !HandleCancelKeyPress();
        }

        System.Console.CancelKeyPress += OnCancelKeyPress;
        try
        {
            var keyTask = _keyboard.RunAsync(HandleCommand, cts.Token);

            var cancelTask = Task.Delay(Timeout.Infinite, cts.Token);
            await Task.WhenAny(keyTask, cancelTask);


            foreach (var workspace in _roster.All)
                workspace.LocalLane.Stop();
            await cts.CancelAsync();
            streamRegistrations.Writer.TryComplete();
            foreach (var workspace in _roster.All)
                workspace.LocalLane.Complete();

            var shutdownTasks = new List<Task> { captureTask, transcribeTask, micTask, micFanOutTask };
            shutdownTasks.AddRange(_agentRuns.Values.Select(run => run.Task));
            shutdownTasks.AddRange(_laneRuns.Values.Select(run => run.Task));
            await Task.WhenAll(shutdownTasks);
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
        }
        finally
        {
            await _loopbackLifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
            try
            {
                foreach (var unregister in _workspaceOthersUnregister.Values)
                    unregister();
                _workspaceOthersUnregister.Clear();
                if (_loopbackSession is { } session)
                {
                    _loopbackSession = null;
                    await session.DisposeAsync().ConfigureAwait(false);
                }
            }
            finally
            {
                _loopbackLifecycleGate.Release();
            }

            System.Console.CancelKeyPress -= OnCancelKeyPress;
            foreach (var run in _agentRuns.Values.Concat(_laneRuns.Values))
                run.Lifetime.Dispose();
            foreach (var workspace in _roster.All)
                workspace.Dispose();
            _runCts = null;
            _activeCts = null;
            _captureCts = null;
        }

        _display.Complete();
    }


    internal bool HandleCommand(InputCommand command)
    {
        if (_agentCreationDialog is { } dialog)
            return HandleAgentCreationCommand(dialog, command);
        if (_sessionRenameDialog is { } renameDialog)
            return HandleSessionRenameCommand(renameDialog, command);

        if (!_display.HasAgents
            && command is not (InputCommand.InterruptOrQuit or InputCommand.OpenAgentCreationDialog))
            return true;

        switch (command)
        {
            case InputCommand.ToggleMicMute:
                SelectedWorkspace.ToggleMicMute();
                return true;

            case InputCommand.ToggleOthersMute:
                SelectedWorkspace.ToggleOthersMute();
                return true;

            case InputCommand.InterruptOrQuit:
                return HandleInterruptRequest(Clock(), InterruptSource.Key)
                       == InterruptOutcome.Continue;

            case InputCommand.SelectNextAgent:
                _display.SelectNextAgent();
                return true;

            case InputCommand.RemoveSelectedAgent:
                RemoveSelectedAgent();
                return true;

            case InputCommand.OpenAgentCreationDialog:
                if (_display.ShowRoster)
                    OpenAgentCreationDialog();
                return true;

            case InputCommand.OpenSessionRenameDialog:
                OpenSessionRenameDialog();
                return true;

            case InputCommand.Scroll scroll:
                _display.Scroll(scroll.Target, scroll.Unit, scroll.Direction);
                return true;

            case InputCommand.InsertCharacter insert:
                _display.InputRow.Append(insert.Character);
                return true;

            case InputCommand.RemoveLastCharacter:
                _display.InputRow.RemoveLastCharacter();
                return true;

            case InputCommand.ClearDraft:
                _display.InputRow.Clear();
                return true;

            case InputCommand.CommitDraft:
                SelectedWorkspace.CommitTypedDraft();
                return true;

            case InputCommand.Ignore:
            case InputCommand.NavigateBack:
            case InputCommand.NavigateForward:
                return true;

            default:


                throw new UnreachableException($"Unhandled input command: {command.GetType().Name}");
        }
    }

    private bool HandleAgentCreationCommand(AgentCreationDialog dialog, InputCommand command)
    {
        switch (command)
        {
            case InputCommand.SelectNextAgent:
            case InputCommand.RemoveSelectedAgent:
                return true;
            case InputCommand.InterruptOrQuit:
                return HandleInterruptRequest(Clock(), InterruptSource.Key)
                       == InterruptOutcome.Continue;
            case InputCommand.Scroll scroll:
                dialog.MoveSelection(scroll.Direction == ScrollDirection.Older ? -1 : 1);
                _display.SetCreationDialog(dialog);
                return true;
            case InputCommand.InsertCharacter insert:
                if (dialog.Stage == AgentCreationStage.Directory && insert.Character == ' ')
                    dialog.ToggleMeetingMode();
                else
                    dialog.InsertRawArgumentCharacter(insert.Character);
                _display.SetCreationDialog(dialog);
                return true;
            case InputCommand.RemoveLastCharacter:
                dialog.RemoveRawArgumentCharacter();
                _display.SetCreationDialog(dialog);
                return true;
            case InputCommand.NavigateBack:
                dialog.NavigateBack();
                _display.SetCreationDialog(dialog);
                return true;
            case InputCommand.NavigateForward:
                dialog.NavigateForward();
                _display.SetCreationDialog(dialog);
                return true;
            case InputCommand.CommitDraft:
                dialog.Confirm();
                if (dialog.Choice is { } choice)
                {
                    var error = CreateAgent(choice);
                    if (error is null)
                    {
                        _agentCreationDialog = null;
                        _display.SetCreationDialog(null);
                    }
                    else
                    {
                        dialog.PrepareRetry(error);
                        _agentCreationDialog = dialog;
                        _display.SetCreationDialog(dialog);
                    }
                }
                else
                    _display.SetCreationDialog(dialog);

                return true;
            case InputCommand.ClearDraft:
                dialog.Cancel();
                _agentCreationDialog = null;
                _display.SetCreationDialog(null);
                return true;
            case InputCommand.ToggleMicMute:
            case InputCommand.ToggleOthersMute:
            case InputCommand.OpenAgentCreationDialog:
            case InputCommand.OpenSessionRenameDialog:
            case InputCommand.Ignore:
                return true;
            default:
                throw new UnreachableException($"Unhandled picker command: {command.GetType().Name}");
        }
    }

    private void OpenAgentCreationDialog()
    {
        _agentCreationDialog = new AgentCreationDialog(
            _installedBackends,
            _defaultBackend,
            _launchDirectory,
            _pickerDirectoryExists,
            _pickerGetDirectories,
            meetingModeAvailable: true,
            meetingModeDefault: false);
        _display.SetCreationDialog(_agentCreationDialog);
    }

    internal AgentCreationDialog? AgentCreationDialogForTests => _agentCreationDialog;
    internal SessionRenameDialog? SessionRenameDialogForTests => _sessionRenameDialog;

    private bool HandleSessionRenameCommand(SessionRenameDialog dialog, InputCommand command)
    {
        switch (command)
        {
            case InputCommand.InterruptOrQuit:
                return HandleInterruptRequest(Clock(), InterruptSource.Key)
                       == InterruptOutcome.Continue;
            case InputCommand.InsertCharacter insert:
                dialog.Insert(insert.Character);
                _display.SetRenameDialog(dialog);
                return true;
            case InputCommand.RemoveLastCharacter:
                dialog.RemoveLastCharacter();
                _display.SetRenameDialog(dialog);
                return true;
            case InputCommand.CommitDraft:
                RenameSelectedWorkspace(dialog);
                return true;
            case InputCommand.ClearDraft:
                _sessionRenameDialog = null;
                _display.SetRenameDialog(null);
                return true;
            case InputCommand.ToggleMicMute:
            case InputCommand.ToggleOthersMute:
            case InputCommand.SelectNextAgent:
            case InputCommand.RemoveSelectedAgent:
            case InputCommand.OpenAgentCreationDialog:
            case InputCommand.OpenSessionRenameDialog:
            case InputCommand.Scroll:
            case InputCommand.NavigateBack:
            case InputCommand.NavigateForward:
            case InputCommand.Ignore:
                return true;
            default:
                throw new UnreachableException($"Unhandled rename dialog command: {command.GetType().Name}.");
        }
    }

    private void OpenSessionRenameDialog()
    {
        if (!_display.ShowRoster || !_display.HasAgents || _display.IsNewAgentSelected
            || _persistRoster is null || _agentCreationDialog is not null
            || _sessionRenameDialog is not null)
            return;

        var workspace = _roster.ById(_display.SelectedAgentId);
        if (workspace is null || !_rosterEntries.Any(entry =>
                string.Equals(entry.Name, workspace.Name, StringComparison.OrdinalIgnoreCase)))
            return;

        _sessionRenameDialog = new SessionRenameDialog(workspace.Name);
        _display.SetRenameDialog(_sessionRenameDialog);
    }

    private void RenameSelectedWorkspace(SessionRenameDialog dialog)
    {
        var workspace = WorkspaceFor(_display.SelectedAgentId);
        if (workspace is null)
            return;

        var currentEntryIndex = _rosterEntries.FindIndex(entry =>
            string.Equals(entry.Name, workspace.Name, StringComparison.OrdinalIgnoreCase));
        if (currentEntryIndex < 0)
            return;

        var otherNames = _rosterEntries
            .Where((_, index) => index != currentEntryIndex)
            .Select(entry => entry.Name);
        if (!dialog.TryValidate(otherNames, out var name))
        {
            _display.SetRenameDialog(dialog);
            return;
        }

        var updatedEntries = _rosterEntries.ToArray();
        updatedEntries[currentEntryIndex] = updatedEntries[currentEntryIndex] with { Name = name };
        try
        {
            _persistRoster!(updatedEntries);
        }
        catch (Exception ex) when (
            ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            dialog.SetError($"Could not save session name: {ex.Message}");
            _display.SetRenameDialog(dialog);
            return;
        }

        _rosterEntries.Clear();
        _rosterEntries.AddRange(updatedEntries);
        workspace.Rename(name);
        _sessionRenameDialog = null;
        _display.SetRenameDialog(null);
    }

    private string? CreateAgent(AgentCreationChoice choice)
    {
        if ((_createWorkspace is null && _createConfiguredWorkspace is null) || _persistRoster is null
                                                                             || _micFanOut is null ||
                                                                             _othersFanOut is null ||
                                                                             _streamMetrics is null
                                                                             || _captureCts is null ||
                                                                             _activeCts is null)
        {
            _logger.LogWarning("New Agent is unavailable before the interactive run is ready");
            return "New Agent is unavailable before the interactive run is ready.";
        }

        AgentWorkspace? workspace = null;
        Action? unregisterStreams = null;
        var previousSelection = _display.SelectedAgentId;
        var previousEntries = _rosterEntries.ToArray();
        var persistenceAttempted = false;
        var paneAdded = false;
        var rosterAdded = false;
        var loopbackGateHeld = false;
        try
        {
            var backend = choice switch
            {
                AgentCreationChoice.BackendChoice selected => selected.Backend,
                _ => throw new UnreachableException($"Unknown agent creation choice: {choice.GetType().Name}.")
            };
            var (created, entry) = _createConfiguredWorkspace is { } createConfiguredWorkspace
                ? createConfiguredWorkspace(_roster.All.Count + 1, choice)
                : _createWorkspace!(_roster.All.Count + 1, backend, choice.Directory);
            workspace = created;
            if (!_display.CanAddAgent(workspace.Id) || !_roster.CanAdd(workspace))
                throw new InvalidOperationException($"Agent '{workspace.Id}' is already registered.");
            _loopbackLifecycleGate.Wait();
            loopbackGateHeld = true;
            persistenceAttempted = true;
            _persistRoster(previousEntries.Append(entry).ToArray());

            _display.AddAgent(workspace.Descriptor);
            paneAdded = true;
            _roster.Add(workspace);
            rosterAdded = true;
            _rosterEntries.Add(entry);
            var workspaceId = workspace.Id;
            workspace.TurnEnded += () => OnWorkspaceTurnEnded(workspaceId);
            workspace.TurnCompleted += () => OnWorkspaceTurnCompleted(workspaceId);
            workspace.SetInputAvailable(_keyboard.IsAvailable);
            unregisterStreams = RegisterWorkspaceStreams(
                workspace, null, _streamMetrics, _micFanOut);
            _workspaceStreamUnregister[workspace.Id] = unregisterStreams;
            if (workspace.SubscribesToOthers)
            {
                try
                {
                    var session = EnsureLoopbackSessionAsync(_activeCts.Token).GetAwaiter().GetResult();
                    RegisterOthersStreamUnderGate(workspace, session, _streamMetrics);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    workspace.SetOthersSubscription(false);
                    workspace.AppendLine($"System audio capture unavailable: {ex.Message}", Display.HistoryColor.Warn);
                    ReconcileLoopbackSessionUnderGateAsync().GetAwaiter().GetResult();
                }
            }

            workspace.AppendLine("🎤 Live transcription + assistant started.");
            if (workspace.SubscribesToOthers)
                workspace.AppendLine("🎤 Me + 🔊 Others — meeting mode, lines labeled Me/Others.");
            workspace.SetStatus(_transcriptionConnected
                    ? "transcription: connected"
                    : "transcription: connecting…",
                _transcriptionConnected ? Display.HistoryColor.Ok : Display.HistoryColor.Warn);
            workspace.SetHint(workspace.IdleHint, Display.HistoryColor.Dim);
            workspace.InitializeDisplay();
            workspace.UpdateTranscript();

            StartWorkspace(workspace, _activeCts.Token);
            _display.SelectAgent(workspace.Id);
            return null;
        }
        catch (Exception ex) when (
            ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            if (_workspaceOthersUnregister.Remove(workspace?.Id ?? "", out var unregisterOthers))
            {
                try
                {
                    unregisterOthers();
                }
                catch (Exception cleanupError) when (cleanupError is InvalidOperationException or IOException
                                                         or ObjectDisposedException)
                {
                    _logger.LogWarning(cleanupError, "Could not fully unregister failed agent Others stream");
                }
            }

            try
            {
                unregisterStreams?.Invoke();
                if (workspace is not null)
                    _workspaceStreamUnregister.Remove(workspace.Id);
            }
            catch (Exception cleanupError) when (
                cleanupError is InvalidOperationException or IOException or ObjectDisposedException)
            {
                _logger.LogWarning(cleanupError, "Could not fully unregister failed agent streams");
            }

            if (workspace is not null)
            {
                if (rosterAdded)
                    _roster.Remove(workspace.Id);
                if (paneAdded)
                    _display.RemoveAgent(workspace.Id, previousSelection);
                workspace.LocalLane.Stop();
                workspace.LocalLane.Complete();
                try
                {
                    workspace.Dispose();
                }
                catch (Exception cleanupError) when (
                    cleanupError is IOException or UnauthorizedAccessException or ObjectDisposedException)
                {
                    _logger.LogWarning(cleanupError, "Could not fully dispose the failed agent workspace");
                }
            }

            if (loopbackGateHeld)
                ReconcileLoopbackSessionUnderGateAsync().GetAwaiter().GetResult();
            if (persistenceAttempted)
            {
                try
                {
                    _persistRoster(previousEntries);
                }
                catch (Exception rollbackError) when (
                    rollbackError is InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    _logger.LogCritical(rollbackError, "Could not roll back a failed agent roster save");
                }
            }

            _rosterEntries.Clear();
            _rosterEntries.AddRange(previousEntries);
            _logger.LogError("Could not create agent workspace: {Message}", ex.Message);
            return $"Could not create agent: {ex.Message}";
        }
        finally
        {
            if (loopbackGateHeld)
                _loopbackLifecycleGate.Release();
        }
    }

    private void RemoveSelectedAgent()
    {
        if (_display.IsNewAgentSelected)
            return;

        var id = _display.SelectedAgentId;
        var workspace = _roster.ById(id);
        if (workspace is null)
            return;

        if (workspace.Descriptor.ParentId is { } parentId)
        {
            lock (_codexChildGate)
            {
                if (workspace.Thread is { } childThreadId)
                    _dismissedCodexChildren.TryAdd((parentId, childThreadId), 0);
            }

            RemoveWorkspace(workspace, parentId);
            if (_display.ShowRoster && _keyboard.IsAvailable && !_display.HasAgents)
                OpenAgentCreationDialog();
            return;
        }

        if (_persistRoster is null)
            return;

        var remainingEntries = _rosterEntries.Where(entry => entry.Name != workspace.Name).ToArray();
        try
        {
            _persistRoster(remainingEntries);
        }
        catch (Exception ex) when (
            ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            workspace.AppendLine($"Could not remove agent: {ex.Message}", Display.HistoryColor.Warn);
            return;
        }

        AgentWorkspace[] children;
        lock (_codexChildGate)
        {
            if (workspace.Agent is CodexAgentService codex
                && codex.ActiveSessionId is { Length: > 0 } parentThreadId)
            {
                _closedCodexParents.TryAdd((id, parentThreadId), 0);
            }

            children = _roster.All
                .Where(candidate => candidate.Descriptor.ParentId == id)
                .ToArray();
        }

        foreach (var child in children)
        {
            if (child.Thread is { } childThreadId)
                _dismissedCodexChildren.TryAdd((id, childThreadId), 0);
            RemoveWorkspace(child, id);
        }

        _rosterEntries.Clear();
        _rosterEntries.AddRange(remainingEntries);

        var remainingIds = _display.AgentIds
            .Where(agentId => agentId != id && children.All(child => child.Id != agentId))
            .ToArray();
        var fallbackId = remainingIds.FirstOrDefault(agentId =>
                             _roster.ById(agentId)?.Descriptor.ParentId is null)
                         ?? remainingIds.FirstOrDefault()
                         ?? "";
        RemoveWorkspace(workspace, fallbackId);
        if (_display.ShowRoster && _keyboard.IsAvailable && !_display.HasAgents)
            OpenAgentCreationDialog();
    }

    private void RemoveWorkspace(AgentWorkspace workspace, string fallbackId)
    {
        _loopbackLifecycleGate.Wait();
        try
        {
            var id = workspace.Id;
            if (_workspaceOthersUnregister.Remove(id, out var unregisterOthers))
                unregisterOthers();
            if (workspace.Descriptor.ParentId is null
                && _workspaceStreamUnregister.Remove(id, out var unregisterStreams))
            {
                unregisterStreams();
            }

            var hasAgentRun = _agentRuns.TryRemove(id, out var agentRun);
            var hasLaneRun = _laneRuns.TryRemove(id, out var laneRun);
            workspace.LocalLane.Stop();
            workspace.LocalLane.Complete();
            if (hasAgentRun)
                agentRun.Lifetime.Cancel();
            if (hasLaneRun)
                laneRun.Lifetime.Cancel();

            try
            {
                Task.WhenAll(new[]
                    {
                        hasAgentRun ? agentRun.Task : null,
                        hasLaneRun ? laneRun.Task : null
                    }.OfType<Task>())
                    .GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.LogWarning(ex, "An agent task failed while removing workspace {AgentId}", id);
            }
            finally
            {
                _roster.Remove(id);
                _display.RemoveAgent(id, fallbackId);
                if (hasAgentRun)
                    agentRun.Lifetime.Dispose();
                if (hasLaneRun)
                    laneRun.Lifetime.Dispose();
                workspace.Dispose();
            }
        }
        finally
        {
            try
            {
                ReconcileLoopbackSessionUnderGateAsync().GetAwaiter().GetResult();
            }
            finally
            {
                _loopbackLifecycleGate.Release();
            }
        }
    }


    private InterruptOutcome HandleInterruptRequest(long now, InterruptSource source)
    {
        if (Volatile.Read(ref _quitRequested) != 0)
            return InterruptOutcome.ForceTerminate;

        string selectedId;
        bool secondPress;
        lock (_quitArmGate)
        {
            selectedId = _display.SelectedAgentId;
            if (_quitArm is { } arm && now - arm.Ticks < QuitWindowMilliseconds)
            {
                _quitArm = null;
                secondPress = true;
            }
            else
            {
                _quitArm = new QuitArm(selectedId, now);
                secondPress = false;
            }
        }

        if (secondPress)
        {
            Interlocked.Exchange(ref _quitRequested, 1);
            var selected = WorkspaceFor(selectedId);


            selected?.AppendLine("⏹ Stopping Sancho…", Display.HistoryColor.Dim);
            _logger.LogDebug("Second Ctrl+C ({Source}): stopping Sancho", source);
            _runCts?.Cancel();
            return InterruptOutcome.Quit;
        }

        var workspace = WorkspaceFor(selectedId);
        if (workspace is null)
            return InterruptOutcome.Continue;


        workspace.TurnState.Suppress();
        if (workspace.Agent?.Interrupt() == true)
        {
            workspace.AppendLine("⏹ Interrupted", Display.HistoryColor.Dim);
            _logger.LogDebug("Interrupted the in-flight assistant turn ({Source})", source);
            return InterruptOutcome.Continue;
        }


        workspace.TurnState.ClearSuppression();
        workspace.AppendLine(
            "⏹ Nothing to interrupt — press Ctrl+C again to quit", Display.HistoryColor.Dim);
        _logger.LogDebug("Ctrl+C with no in-flight turn: quit armed ({Source})", source);
        return InterruptOutcome.Continue;
    }


    internal bool HandleCancelKeyPress()
        => HandleInterruptRequest(Clock(), InterruptSource.Signal) == InterruptOutcome.ForceTerminate;


    private void OnWorkspaceTurnEnded(string workspaceId)
    {
        lock (_quitArmGate)
        {
            if (_quitArm is { } arm && arm.WorkspaceId == workspaceId)
                _quitArm = null;
        }
    }

    private void OnWorkspaceTurnCompleted(string workspaceId)
    {
        if (!_display.ShowRoster
            || _activeCts is not { IsCancellationRequested: false }
            || _roster.ById(workspaceId) is not { Descriptor.ParentId: null } workspace
            || workspace.Agent is not CodexAgentService codex)
        {
            return;
        }

        DiscoverCodexChildren(workspace, codex);
    }

    private void DiscoverCodexChildren(AgentWorkspace parent, CodexAgentService codex)
    {
        var createChildWorkspace = _createCodexChildWorkspace;
        if (createChildWorkspace is null
            || _activeCts is not { IsCancellationRequested: false } activeCts
            || codex.ActiveSessionId is not { Length: > 0 } parentThreadId)
            return;

        IReadOnlyList<AgentService.SessionSummary> sessions;
        try
        {
            sessions = codex.ListSessions(parent.Directory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            _logger.LogWarning(ex, "Could not inspect Codex subagents for workspace {WorkspaceId}", parent.Id);
            return;
        }

        foreach (var session in sessions
                     .Where(session => session.Resume == AgentService.ResumeClassification.Subagent
                                       && session.ParentThreadId == parentThreadId)
                     .OrderBy(session => session.Id, StringComparer.Ordinal))
        {
            lock (_codexChildGate)
            {
                if (_closedCodexParents.ContainsKey((parent.Id, parentThreadId))
                    || _dismissedCodexChildren.ContainsKey((parent.Id, session.Id))
                    || _roster.All.Any(workspace => workspace.Descriptor.ParentId == parent.Id
                                                    && workspace.Thread == session.Id))
                {
                    continue;
                }

                AgentWorkspace? child = null;
                try
                {
                    child = createChildWorkspace(parent, session);
                    if (child.Descriptor.ParentId != parent.Id || child.Thread != session.Id)
                        throw new InvalidOperationException(
                            "The child workspace factory returned mismatched Codex subagent identity.");
                    if (!_roster.CanAdd(child))
                    {
                        child.Dispose();
                        continue;
                    }

                    _roster.Add(child);
                    _display.AddAgent(child.Descriptor);
                    child.TurnEnded += () => OnWorkspaceTurnEnded(child.Id);
                    child.SetInputAvailable(_keyboard.IsAvailable);
                    child.SetStatus(_transcriptionConnected
                            ? "transcription: connected"
                            : "transcription: connecting…",
                        _transcriptionConnected ? Display.HistoryColor.Ok : Display.HistoryColor.Warn);
                    child.SetHint(child.IdleHint, Display.HistoryColor.Dim);
                    child.InitializeDisplay();
                    child.PrintContinuedSession();
                    child.AppendLine("Subagent session discovered.", Display.HistoryColor.Dim);
                    child.UpdateTranscript();
                    StartWorkspace(child, activeCts.Token);
                }
                catch (Exception ex) when (
                    ex is InvalidOperationException or IOException or UnauthorizedAccessException or ArgumentException)
                {
                    if (child is not null)
                        RemoveWorkspace(child, parent.Id);
                    _logger.LogWarning(ex, "Could not open Codex subagent {ThreadId} under {WorkspaceId}", session.Id,
                        parent.Id);
                    parent.AppendLine(
                        $"Could not open subagent {session.Id[..Math.Min(session.Id.Length, 8)]}: {ex.Message}",
                        Display.HistoryColor.Warn);
                }
            }
        }
    }

    private readonly record struct QuitArm(string WorkspaceId, long Ticks);


    internal void CommitTypedDraft() => SelectedWorkspace.CommitTypedDraft();


    internal bool SubmitUtterance(string text, bool fromMic)
    {
        SelectedWorkspace.SpeechClock = Clock;
        return SelectedWorkspace.SubmitUtterance(text, fromMic);
    }


    internal void TryFlushBuffer()
    {
        SelectedWorkspace.SpeechClock = Clock;
        SelectedWorkspace.TryFlushBuffer();
    }


    internal Task ConsumeAgentEventsAsync(
        IAsyncEnumerable<AgentEvent> events, CancellationTokenSource lifetime)
        => Workspace.ConsumeAgentEventsAsync(events, lifetime);


    internal Task ConsumeTranscriptionEvents(
        IAsyncEnumerable<TranscriptionEvent> events,
        CancellationTokenSource captureCts,
        CancellationToken ct)
        => ConsumeTranscriptionEventsCore(events, captureCts, ct);


    internal Task ConsumeLocalCommandsAsync(CancellationToken ct)
        => Workspace.LocalLane.RunAsync(ct);


    internal void RenderStatus()
    {
        if (WorkspaceFor(_display.SelectedAgentId) is { } workspace)
            workspace.RenderStatus();
        else
            _display.Refresh();
    }


    internal void PrintContinuedSession() => SelectedWorkspace.PrintContinuedSession();


    private async Task RunMultiTranscriptionLoopAsync(
        ChannelReader<(string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)> streams,
        ConcurrentDictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics> metrics,
        CancellationTokenSource captureCts,
        CancellationToken ct)
        => await ConsumeTranscriptionEventsCore(
            _transcriptionService.TranscribeStreamsAsync(streams, metrics, ct), captureCts, ct);

    private Action RegisterWorkspaceStreams(
        AgentWorkspace workspace,
        List<(string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)>? initialStreams,
        ConcurrentDictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics> metrics,
        StreamFanOut micFanOut)
    {
        var micMetrics = metrics.GetOrAdd((workspace.Id, true), _ => new TranscriptionStreamMetrics());
        workspace.SetStreamMetrics(true, micMetrics);
        var micChannel = CreateAgentAudioChannel();
        var micStreamLifetime = CancellationTokenSource.CreateLinkedTokenSource(_runCts?.Token ?? CancellationToken.None);
        micFanOut.Subscribe(workspace.Id, new GatedAudioWriter(micChannel.Writer, workspace.MicMute));
        var micStream = (workspace.Id, true, micChannel.Reader.ReadAllAsync(micStreamLifetime.Token));

        var cleaned = 0;

        void Unregister()
        {
            if (Interlocked.Exchange(ref cleaned, 1) != 0)
                return;
            micFanOut.Unsubscribe(workspace.Id);
            micStreamLifetime.Cancel();
            micStreamLifetime.Dispose();
            micChannel.Writer.TryComplete();
            metrics.TryRemove((workspace.Id, true), out _);
        }

        try
        {
            if (initialStreams is not null)
            {
                initialStreams.Add(micStream);
            }
            else
            {
                if (!(_streamWriter?.TryWrite(micStream) ?? false))
                    throw new InvalidOperationException("Transcription streams are no longer accepting agents.");
            }
        }
        catch
        {
            Unregister();
            throw;
        }

        workspace.FailedEvent += Unregister;
        return Unregister;
    }

    private Action RegisterOthersStream(
        AgentWorkspace workspace,
        ConcurrentDictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics> metrics,
        StreamFanOut othersFanOut)
    {
        var othersMetrics = metrics.GetOrAdd((workspace.Id, false), _ => new TranscriptionStreamMetrics());
        workspace.SetStreamMetrics(false, othersMetrics);
        var channel = CreateAgentAudioChannel();
        var streamLifetime = CancellationTokenSource.CreateLinkedTokenSource(_runCts?.Token ?? CancellationToken.None);
        othersFanOut.Subscribe(workspace.Id, new GatedAudioWriter(channel.Writer, workspace.OthersMute));
        var stream = (workspace.Id, false, channel.Reader.ReadAllAsync(streamLifetime.Token));
        if (!(_streamWriter?.TryWrite(stream) ?? false))
        {
            othersFanOut.Unsubscribe(workspace.Id);
            streamLifetime.Cancel();
            streamLifetime.Dispose();
            channel.Writer.TryComplete();
            metrics.TryRemove((workspace.Id, false), out _);
            throw new InvalidOperationException("Transcription streams are no longer accepting agents.");
        }

        var cleaned = 0;

        void OnWorkspaceFailed()
        {
            _ = HandleWorkspaceOthersFailureAsync(workspace, Unregister);
        }

        void Unregister()
        {
            if (Interlocked.Exchange(ref cleaned, 1) != 0)
                return;
            workspace.FailedEvent -= OnWorkspaceFailed;
            othersFanOut.Unsubscribe(workspace.Id);
            streamLifetime.Cancel();
            streamLifetime.Dispose();
            channel.Writer.TryComplete();
            metrics.TryRemove((workspace.Id, false), out _);
        }

        workspace.FailedEvent += OnWorkspaceFailed;
        return Unregister;
    }

    private static Channel<byte[]> CreateAgentAudioChannel()
        => Channel.CreateBounded<byte[]>(new BoundedChannelOptions(
            BufferedAudioSeconds * 1000 / AudioChunkMilliseconds)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
            SingleWriter = false
        });

    private void RegisterOthersStreamUnderGate(
        AgentWorkspace workspace,
        LoopbackCaptureSession session,
        ConcurrentDictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics> metrics)
    {
        if (workspace.IsFailed
            || !_roster.All.Contains(workspace)
            || !workspace.SubscribesToOthers
            || !ReferenceEquals(_loopbackSession, session)
            || !session.IsLive)
        {
            throw new InvalidOperationException("System audio capture is no longer available for this agent.");
        }

        _workspaceOthersUnregister[workspace.Id] = RegisterOthersStream(
            workspace, metrics, session.FanOut);
    }

    private async Task HandleWorkspaceOthersFailureAsync(AgentWorkspace workspace, Action unregister)
    {
        await _loopbackLifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (_workspaceOthersUnregister.TryGetValue(workspace.Id, out var current)
                && ReferenceEquals(current, unregister))
            {
                _workspaceOthersUnregister.Remove(workspace.Id);
                unregister();
            }

            workspace.SetOthersSubscription(false);
            await ReconcileLoopbackSessionUnderGateAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not reconcile system audio after workspace {AgentId} failed", workspace.Id);
        }
        finally
        {
            _loopbackLifecycleGate.Release();
        }
    }

    private async Task<LoopbackCaptureSession> EnsureLoopbackSessionAsync(CancellationToken runToken)
    {
        if (_loopbackSession is not null)
        {
            return _loopbackSession.IsLive
                ? _loopbackSession
                : throw new InvalidOperationException("System audio capture ended before an agent could subscribe.");
        }

        var session = new LoopbackCaptureSession(
            _audioSourceFactory.CreateLoopbackCapture(),
            _othersFanOut ?? throw new InvalidOperationException("Audio fan-out is not ready."),
            () => _roster.All.Select(workspace => workspace.OthersMonitor), _logger, runToken);
        _loopbackSession = session;
        try
        {
            await session.StartAsync().ConfigureAwait(false);
            _ = ObserveLoopbackSessionAsync(session, runToken);
            return session.IsLive
                ? session
                : throw new InvalidOperationException("System audio capture ended before an agent could subscribe.");
        }
        catch
        {
            if (ReferenceEquals(_loopbackSession, session))
                _loopbackSession = null;
            await session.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    private async Task ReconcileLoopbackSessionUnderGateAsync()
    {
        foreach (var (agentId, unregister) in _workspaceOthersUnregister.ToArray())
        {
            var workspace = _roster.ById(agentId);
            if (workspace is not null && !workspace.IsFailed && workspace.SubscribesToOthers)
                continue;

            _workspaceOthersUnregister.Remove(agentId);
            unregister();
        }

        if (_roster.All.Any(workspace => !workspace.IsFailed && workspace.SubscribesToOthers))
            return;

        if (_loopbackSession is { } session)
        {
            _loopbackSession = null;
            await session.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task ObserveLoopbackSessionAsync(
        LoopbackCaptureSession session,
        CancellationToken runToken)
    {
        try
        {
            await session.Completion.ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogError(ex, "System audio capture ended unexpectedly");
        }

        await _loopbackLifecycleGate.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            if (runToken.IsCancellationRequested || !ReferenceEquals(_loopbackSession, session))
                return;

            _loopbackSession = null;
            foreach (var workspace in _roster.All.Where(workspace => workspace.SubscribesToOthers).ToArray())
            {
                if (_workspaceOthersUnregister.Remove(workspace.Id, out var unregister))
                    unregister();
                workspace.SetOthersSubscription(false);
                workspace.AppendLine("System audio capture ended; Others audio is no longer active.",
                    Display.HistoryColor.Warn);
            }

            await session.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            _loopbackLifecycleGate.Release();
        }
    }

    private void StartWorkspace(AgentWorkspace workspace, CancellationToken runToken)
    {
        if (workspace.Agent is { } agent)
        {
            var lifetime = CancellationTokenSource.CreateLinkedTokenSource(runToken);
            var run = (lifetime, workspace.ConsumeAgentEventsAsync(agent.RunAsync(lifetime.Token), lifetime));
            if (!_agentRuns.TryAdd(workspace.Id, run))
                throw new InvalidOperationException($"Agent run '{workspace.Id}' is already registered.");
        }

        var laneLifetime = CancellationTokenSource.CreateLinkedTokenSource(runToken);
        var laneRun = (laneLifetime, workspace.LocalLane.RunAsync(laneLifetime.Token));
        if (!_laneRuns.TryAdd(workspace.Id, laneRun))
            throw new InvalidOperationException($"Local command lane '{workspace.Id}' is already registered.");
    }

    private static async Task PumpFanOutAsync(
        ChannelReader<byte[]> reader,
        StreamFanOut fanOut,
        CancellationToken ct)
    {
        try
        {
            await foreach (var chunk in reader.ReadAllAsync(ct))
                fanOut.Publish(chunk);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        finally
        {
            fanOut.Complete();
        }
    }

    private sealed class GatedAudioWriter(
        ChannelWriter<byte[]> inner,
        StreamMute mute) : ChannelWriter<byte[]>
    {
        public override bool TryWrite(byte[] item) => mute.Forward(item, inner);

        public override ValueTask<bool> WaitToWriteAsync(CancellationToken cancellationToken = default)
            => inner.WaitToWriteAsync(cancellationToken);

        public override ValueTask WriteAsync(byte[] item, CancellationToken cancellationToken = default)
        {
            if (cancellationToken.IsCancellationRequested)
                return ValueTask.FromCanceled(cancellationToken);
            if (!TryWrite(item))
                return ValueTask.FromException(new ChannelClosedException());
            return ValueTask.CompletedTask;
        }

        public override bool TryComplete(Exception? error = null) => inner.TryComplete(error);
    }


    private async Task ConsumeTranscriptionEventsCore(
        IAsyncEnumerable<TranscriptionEvent> events,
        CancellationTokenSource captureCts,
        CancellationToken ct)
    {
        await foreach (var evt in events.WithCancellation(ct))
        {
            if (evt is TranscriptionEvent.Failed)
                await captureCts.CancelAsync();
            if (evt is TranscriptionEvent.Connected)
                _transcriptionConnected = true;
            if (evt is TranscriptionEvent.Connected or TranscriptionEvent.Failed or TranscriptionEvent.Reconnecting)
            {
                foreach (var workspace in _roster.All.Where(workspace => !workspace.IsFailed))
                {
                    workspace.SpeechClock = Clock;
                    workspace.ApplyTranscriptionEvent(evt, captureCts);
                }
            }
            else if (evt is IAgentTranscriptionEvent { AgentId: { } agentId }
                     && _roster.ById(agentId) is { } workspace)
            {
                workspace.SpeechClock = Clock;
                workspace.ApplyTranscriptionEvent(evt, captureCts);
            }
            else if (WorkspaceFor(_display.SelectedAgentId) is { } selected)
            {
                selected.SpeechClock = Clock;
                selected.ApplyTranscriptionEvent(evt, captureCts);
            }
        }
    }


    private async Task MonitorMicAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                foreach (var workspace in _roster.All)
                {
                    workspace.SpeechClock = Clock;
                    workspace.TickSpeechHold();
                }

                RenderStatus();
                await Task.Delay(100, ct);
            }
        }
        catch (OperationCanceledException)
        {
        }
    }


    internal static string LevelMeter(double level)
    {
        const string ramp = "▁▂▃▄▅▆▇█";
        var db = 20 * Math.Log10(Math.Max(level, 1e-6));
        var t = Math.Clamp((db + 50) / 50, 0, 1);
        var filled = Math.Clamp((int)Math.Round(t * ramp.Length), 0, ramp.Length);
        var shell = ramp[filled..];

        var green = Display.HistoryColor.Ok.Ansi;
        var reset = Display.HistoryColor.Default.Ansi;
        return $"[{green}{ramp[..filled]}{reset}{shell}]{reset}";
    }


    internal static Display.HistoryColor? SpeakerColor(bool fromMic, bool meeting)
        => meeting
            ? fromMic ? Display.HistoryColor.Me : Display.HistoryColor.Others
            : null;
}
