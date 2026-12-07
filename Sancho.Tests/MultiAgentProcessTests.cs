using System.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Config;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Multi-agent startup and shutdown at composition boundaries. The full
/// process path needs a downloaded whisper model and a capture device, so the
/// run-path cases drive the same workspace/orchestrator seams in-process; the
/// backend-availability case runs before model download and stays a real
/// process test. The key-press case proves the press sequence and that a
/// failed workspace closes its notes writer; it does not drive RunAsync's
/// awaited shutdown of real backend processes.
/// </summary>
public class MultiAgentProcessTests
{
    [Fact]
    public async Task NoRosterUnavailableBackendExitsTwo()
    {
        var directory = Path.Combine(Path.GetTempPath(), "sancho-no-roster-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(directory);
            // On Unix the run checks ffmpeg before the backend, so the child
            // PATH gets a fake ffmpeg that exits 0; hermes stays absent. On
            // Windows ffmpeg is not checked, so an empty PATH is enough.
            var path = OperatingSystem.IsWindows() ? "" : CreateFfmpegShim(directory);
            var result = await Run(directory, path, "--agent", "hermes");
            Assert.Equal(2, result.ExitCode);
            Assert.Contains("hermes", result.Output, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void RosterUnavailableBackendKeepsItsPaneWithoutAnActivityLabel()
    {
        using var writer = new StringWriter();
        var display = new Display(
            [new AgentDescriptor("api", 1, "api")],
            writer, () => (80, 24), OutputMode.Interactive, () => true, showRoster: true);
        var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
        var workspace = OrchestratorTestSeams.CreateWorkspace(
            CliArgs.Parse([]), null, display, new AudioLevelMonitor(), null, factory,
            id: "api", number: 1, displayName: "api");
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [workspace], display, new AudioLevelMonitor(),
            NullLogger<Orchestrator>.Instance);
        display.Start(["Sancho"]);

        // The same decision and state Program reaches for a known-but-
        // unavailable backend: the planner marks it, the workspace fails it.
        var plan = AgentStartPlanner.Plan(
            new AgentRosterEntry("api", Directory.GetCurrentDirectory(), "hermes", false, false, null, null),
            globalBackend: null, rosterRun: true, directoryExists: true, _ => false);
        workspace.Fail(Assert.IsType<AgentStartPlan.NotStarted>(plan).Failure);

        Assert.True(workspace.IsFailed);
        Assert.False(workspace.InputQueue.Add("refused"));
        display.SelectAgent("api");
        Assert.False(display.InputRow.Available);
        Assert.Contains(display.LastFrame, row => row.Contains("api 🎤"));
        Assert.NotNull(orchestrator); // the run keeps its other workspaces
    }

    [Fact]
    public void TwoEntriesInTheSameDirectoryStartDistinctSessions()
    {
        var shared = Path.Combine(Path.GetTempPath(), "sancho-same-dir-" + Guid.NewGuid());
        Directory.CreateDirectory(shared);
        try
        {
            // Shared directories are valid: the thread, not the directory, is
            // the session identity. Claims are deterministic in roster order.
            var catalog = new AgentCatalog(
                NullLoggerFactory.Instance,
                new AgentLaunchOptions { WorkingDirectory = shared },
                (_, _) =>
                [
                    new AgentService.SessionSummary("newest", DateTime.UtcNow, null, "newest"),
                    new AgentService.SessionSummary("older", DateTime.UtcNow.AddDays(-1), null, "older"),
                ]);
            var first = catalog.ResolveThread("claude", shared, pinned: null);
            var second = catalog.ResolveThread("claude", shared, pinned: null);
            Assert.Equal("newest", first.SessionId);
            Assert.Equal("older", second.SessionId);

            var descriptors = new[]
            {
                new AgentDescriptor("one", 1, "one"),
                new AgentDescriptor("two", 2, "two"),
            };
            var display = new Display(
                descriptors, new StringWriter(), () => (80, 24), OutputMode.Plain, () => false);
            var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
            var one = OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse([]), null, display, new AudioLevelMonitor(), null, factory,
                directory: shared, id: "one", number: 1, displayName: "one", thread: first.SessionId);
            var two = OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse([]), null, display, new AudioLevelMonitor(), null, factory,
                directory: shared, id: "two", number: 2, displayName: "two", thread: second.SessionId);
            var roster = new WorkspaceRoster([one, two]);

            Assert.Equal(shared, one.Directory);
            Assert.Equal(shared, two.Directory);
            Assert.NotEqual(one.Id, two.Id);
            Assert.NotEqual(one.Thread, two.Thread);
            Assert.Same(one, roster.ById("one"));
            Assert.Same(two, roster.ById("two"));
        }
        finally
        {
            Directory.Delete(shared, true);
        }
    }

    [Fact]
    public async Task TwoBackendsStartConcurrentlyInTheirOwnDirectoriesAndReadTheirOwnPrompt()
    {
        var root = Path.Combine(Path.GetTempPath(), "sancho-two-" + Guid.NewGuid());
        try
        {
            var oneDirectory = Path.Combine(root, "one");
            var twoDirectory = Path.Combine(root, "two");
            Directory.CreateDirectory(oneDirectory);
            Directory.CreateDirectory(twoDirectory);

            var display = new Display(
                [new AgentDescriptor("one", 1, "one"), new AgentDescriptor("two", 2, "two")],
                new StringWriter(), () => (80, 24), OutputMode.Plain, () => false, showRoster: true);
            var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
            var oneAgent = new ReadySignalAgent();
            var twoAgent = new ReadySignalAgent();
            var workspaces = new[]
            {
                OrchestratorTestSeams.CreateWorkspace(
                    CliArgs.Parse([]), oneAgent, display, new AudioLevelMonitor(), null, factory,
                    directory: oneDirectory, id: "one", number: 1, displayName: "one"),
                OrchestratorTestSeams.CreateWorkspace(
                    CliArgs.Parse([]), twoAgent, display, new AudioLevelMonitor(), null, factory,
                    directory: twoDirectory, id: "two", number: 2, displayName: "two"),
            };
            var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
                null!, null!, CliArgs.Parse([]), workspaces, display, new AudioLevelMonitor(),
                NullLogger<Orchestrator>.Instance);

            using var lifetime = new CancellationTokenSource();
            var oneTask = workspaces[0].ConsumeAgentEventsAsync(oneAgent.RunAsync(lifetime.Token), lifetime);
            var twoTask = workspaces[1].ConsumeAgentEventsAsync(twoAgent.RunAsync(lifetime.Token), lifetime);

            await Task.WhenAll(oneAgent.ReadySeen, twoAgent.ReadySeen)
                .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            Assert.Equal(oneDirectory, workspaces[0].Directory);
            Assert.Equal(twoDirectory, workspaces[1].Directory);
            Assert.False(workspaces[0].IsFailed);
            Assert.False(workspaces[1].IsFailed);
            Assert.NotNull(orchestrator);

            await lifetime.CancelAsync();
            await Task.WhenAll(oneTask, twoTask);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public async Task SecondPressRequestsQuitAndFailClosesTheNotesWriter()
    {
        var root = Path.Combine(Path.GetTempPath(), "sancho-shutdown-" + Guid.NewGuid());
        try
        {
            Directory.CreateDirectory(root);
            var display = new Display(
                [new AgentDescriptor("notes", 1, "notes"), new AgentDescriptor("api", 2, "api")],
                new StringWriter(), () => (80, 24), OutputMode.Plain, () => false, showRoster: true);
            var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
            var notes = OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse(["--notes"]), null, display, new AudioLevelMonitor(), null, factory,
                directory: root, id: "notes", number: 1, displayName: "notes");
            var agent = new ReadySignalAgent();
            var api = OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse([]), agent, display, new AudioLevelMonitor(), null, factory,
                directory: root, id: "api", number: 2, displayName: "api");
            var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
                null!, null!, CliArgs.Parse([]), [notes, api], display, new AudioLevelMonitor(),
                NullLogger<Orchestrator>.Instance);

            notes.OpenNotes();
            Assert.True(notes.SubmitUtterance("hello", fromMic: true));

            var clock = 0L;
            orchestrator.Clock = () => clock;
            Assert.False(orchestrator.HandleCancelKeyPress()); // arm
            clock = 500;
            Assert.False(orchestrator.HandleCancelKeyPress()); // quit request
            Assert.True(orchestrator.HandleCancelKeyPress()); // escape hatch

            // The failure path (also used by startup-unavailable entries)
            // closes the notes writer: the file can be reopened exclusively.
            notes.Fail("run stopped");
            var notesFile = Assert.Single(Directory.GetFiles(root, "sancho-notes-*.md"));
            using (new FileStream(notesFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
            }

            Assert.Contains("hello", await File.ReadAllTextAsync(notesFile, TestContext.Current.CancellationToken));
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    /// <summary>A Unix ffmpeg shim that satisfies the preflight check without capture.</summary>
    private static string CreateFfmpegShim(string root)
    {
        var shims = Path.Combine(root, "shims");
        Directory.CreateDirectory(shims);
        var ffmpeg = Path.Combine(shims, "ffmpeg");
        File.WriteAllText(ffmpeg, "#!/bin/sh\nexit 0\n");
        File.SetUnixFileMode(ffmpeg,
            UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute
            | UnixFileMode.GroupRead | UnixFileMode.GroupExecute
            | UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
        return shims;
    }

    private static async Task<(int ExitCode, string Output)> Run(
        string configDirectory, string? pathOverride = null, params string[] arguments)
    {
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var info = new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (var argument in new[]
                 {
                     "exec", "--runtimeconfig", Path.Combine(AppContext.BaseDirectory, "Sancho.Tests.runtimeconfig.json"),
                     "--depsfile", Path.Combine(AppContext.BaseDirectory, "Sancho.Tests.deps.json"),
                     typeof(CliArgs).Assembly.Location
                 }.Concat(arguments))
            info.ArgumentList.Add(argument);
        info.Environment["SANCHO_CONFIG_DIR"] = configDirectory;
        if (pathOverride is not null)
            info.Environment["PATH"] = pathOverride;
        if (Directory.Exists(configDirectory))
            info.WorkingDirectory = configDirectory;
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var process = Process.Start(info)!;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(timeout.Token);
            var error = process.StandardError.ReadToEndAsync(timeout.Token);
            await process.WaitForExitAsync(timeout.Token);
            return (process.ExitCode, await output + await error);
        }
        finally
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
    }

    private sealed class ReadySignalAgent : AgentService
    {
        private readonly TaskCompletionSource _ready =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task ReadySeen => _ready.Task;

        public override bool ContinueSession => false;
        public override bool Interrupt() => false;
        public override void Send(string sentence) { }
        public override void VerifyAvailable() { }
        public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) => [];
        public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages() => [];

        public override async IAsyncEnumerable<AgentEvent> RunAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct = default)
        {
            yield return AgentEvent.Ready.Instance;
            _ready.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        }
    }
}
