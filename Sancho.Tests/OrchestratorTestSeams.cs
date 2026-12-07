using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Config;
using Sancho.Console.Input;
using Sancho.Console.LocalCommands;
using Sancho.Console.Orchestration;
using Sancho.Console.Transcription;

namespace Sancho.Tests;

/// <summary>
/// The construction seam every test shares: the one place the Orchestrator's
/// collaborators are assembled and its private fields are reached. A new
/// required collaborator is added here once, not at every call site.
/// </summary>
internal static class OrchestratorTestSeams
{
    internal static Orchestrator Create(
        AudioSourceFactory audioSourceFactory,
        LocalTranscriptionService transcriptionService,
        CliArgs cliArgs,
        AgentService? agentService,
        Display display,
        AudioLevelMonitor micMonitor,
        ILocalCommandRunner? commandRunner = null,
        ILogger<Orchestrator>? logger = null,
        ILoggerFactory? loggerFactory = null,
        bool subscribesToOthers = false)
    {
        var resolvedLogger = logger ?? NullLogger<Orchestrator>.Instance;
        var factory = loggerFactory ?? new DelegatingLoggerFactory(resolvedLogger);
        return CreateWithWorkspaces(
            audioSourceFactory,
            transcriptionService,
            cliArgs,
            [CreateWorkspace(cliArgs, agentService, display, micMonitor, commandRunner, factory,
                subscribesToOthers: subscribesToOthers)],
            display,
            micMonitor,
            resolvedLogger);
    }

    /// <summary>
    /// Builds one workspace for the seam. The CLI's --notes flag, not a null
    /// backend, decides notes mode: several display tests use a null agent to
    /// avoid a backend while still writing transcription output.
    /// </summary>
    internal static AgentWorkspace CreateWorkspace(
        CliArgs cliArgs,
        AgentService? agentService,
        Display display,
        AudioLevelMonitor micMonitor,
        ILocalCommandRunner? commandRunner,
        ILoggerFactory factory,
        string? directory = null,
        string? id = null,
        int number = 1,
        string? displayName = null,
        string? thread = null,
        bool subscribesToOthers = false)
    {
        var workspace = new AgentWorkspace(
            new AgentDescriptor(id ?? display.SelectedAgentId, number, displayName ?? id ?? display.SelectedAgentId),
            agentService,
            directory ?? ResolveDirectory(cliArgs),
            notesMode: cliArgs.Notes,
            subscribesToOthers,
            thread,
            new StreamMute(),
            new StreamMute(),
            display,
            micMonitor,
            commandRunner ?? NoLocalCommands.Instance,
            factory.CreateLogger<AgentWorkspace>(),
            factory.CreateLogger<LocalLane>());
        workspace.InitializeDisplay();
        return workspace;
    }

    internal static Orchestrator CreateWithWorkspaces(
        AudioSourceFactory audioSourceFactory,
        LocalTranscriptionService transcriptionService,
        CliArgs cliArgs,
        IReadOnlyList<AgentWorkspace> workspaces,
        Display display,
        AudioLevelMonitor micMonitor,
        ILogger<Orchestrator>? logger = null,
        IReadOnlyList<AgentRosterEntry>? rosterEntries = null,
        Func<int, string?, string, (AgentWorkspace Workspace, AgentRosterEntry Entry)>? createWorkspace = null,
        Action<IReadOnlyList<AgentRosterEntry>>? persistRoster = null,
        KeyboardInput? keyboard = null,
        IReadOnlyList<string>? installedBackends = null,
        string? defaultBackend = null,
        string? launchDirectory = null,
        Func<string, bool>? pickerDirectoryExists = null,
        Func<string, string[]>? pickerGetDirectories = null)
        => new(audioSourceFactory, transcriptionService, cliArgs, workspaces, display, micMonitor,
            logger ?? NullLogger<Orchestrator>.Instance, rosterEntries, createWorkspace, persistRoster,
            keyboard, installedBackends, defaultBackend, launchDirectory,
            pickerDirectoryExists, pickerGetDirectories);

    private static string ResolveDirectory(CliArgs cliArgs)
        // Keep a missing --dir as missing: the local lane must give up, exactly
        // as the old ResolveWorkingDirectory-based lane did.
        => Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(cliArgs.DirectoryPath ?? Directory.GetCurrentDirectory()));

    internal static void SetNotes(Orchestrator orchestrator, StreamWriter writer)
        => orchestrator.Workspace.Notes.Attach(writer);

    /// <summary>The selected pane's history as one string, for assertions.</summary>
    internal static string History(Display display)
        => string.Join('\n', display.History.Snapshot().Select(line => line.Text));
}

/// <summary>
/// Routes every category to the one captured logger, so the workspace and lane
/// logs land in the same list a test already asserts against.
/// </summary>
internal sealed class DelegatingLoggerFactory(ILogger logger) : ILoggerFactory
{
    public ILogger CreateLogger(string categoryName) => logger;
    public void AddProvider(ILoggerProvider provider) { }
    public void Dispose() { }
}

/// <summary>The default local runner for tests that never execute a command.</summary>
internal sealed class NoLocalCommands : ILocalCommandRunner
{
    public static readonly NoLocalCommands Instance = new();

    public Task<LocalCommandResult> RunAsync(
        string command,
        string workingDirectory,
        Action<string> onOutputLine,
        CancellationToken ct)
        => Task.FromResult<LocalCommandResult>(new LocalCommandResult.Completed(0));
}

/// <summary>
/// A configurable local runner: records each command, emits the configured
/// lines, and returns the configured result. No host shell is started.
/// </summary>
internal sealed class FakeLocalCommandRunner : ILocalCommandRunner
{
    private readonly List<string> _commands = [];

    public string[] Lines { get; init; } = [];
    public LocalCommandResult Result { get; init; } = new LocalCommandResult.Completed(0);
    public string? Command { get; private set; }
    public string? WorkingDirectory { get; private set; }

    /// <summary>
    /// Completes when a second command starts. Because the lane runs commands
    /// serially, this proves the first command's presentation has fully
    /// returned; a test can enqueue a sentinel instead of polling the chat.
    /// </summary>
    public TaskCompletionSource SecondCallStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public IReadOnlyList<string> Commands
    {
        get
        {
            lock (_commands)
                return _commands.ToArray();
        }
    }

    public Task<LocalCommandResult> RunAsync(
        string command,
        string workingDirectory,
        Action<string> onOutputLine,
        CancellationToken ct)
    {
        Command = command;
        WorkingDirectory = workingDirectory;
        lock (_commands)
        {
            _commands.Add(command);
            if (_commands.Count == 2)
                SecondCallStarted.TrySetResult();
        }

        foreach (var line in Lines)
            onOutputLine(line);
        return Task.FromResult(Result);
    }
}

/// <summary>
/// A runner that emits one line, signals that it started, and blocks until
/// cancelled, returning <see cref="LocalCommandResult.Cancelled"/>.
/// </summary>
internal sealed class BlockingLocalCommandRunner : ILocalCommandRunner
{
    public string[] Lines { get; init; } = ["before"];
    public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool ObservedCancellation { get; private set; }

    public async Task<LocalCommandResult> RunAsync(
        string command,
        string workingDirectory,
        Action<string> onOutputLine,
        CancellationToken ct)
    {
        foreach (var line in Lines)
            onOutputLine(line);
        Started.TrySetResult();
        try
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new LocalCommandResult.Completed(0);
        }
        catch (OperationCanceledException)
        {
            ObservedCancellation = true;
            return new LocalCommandResult.Cancelled();
        }
    }
}

/// <summary>Records agent deliveries; optionally throws on send or reports an interrupt.</summary>
internal sealed class RecordingAgent : AgentService
{
    public List<string> Sent { get; } = [];
    public bool ThrowOnSend { get; set; }
    public bool InterruptResult { get; set; }
    public int InterruptCount { get; private set; }
    public Action? OnInterrupt { get; set; }

    public override bool ContinueSession => false;
    public override bool Interrupt()
    {
        InterruptCount++;
        OnInterrupt?.Invoke();
        return InterruptResult;
    }
    public override void VerifyAvailable() { }
    public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) => [];
    public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages() => [];

    public override void Send(string sentence)
    {
        if (ThrowOnSend)
            throw new IOException("send failed");
        Sent.Add(sentence);
    }

    public override IAsyncEnumerable<AgentEvent> RunAsync(CancellationToken ct = default) => Empty();

    private static async IAsyncEnumerable<AgentEvent> Empty()
    {
        await Task.CompletedTask;
        yield break;
    }
}
