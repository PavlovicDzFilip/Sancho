using System.Runtime.CompilerServices;
using System.Reflection;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Config;
using Sancho.Console.Input;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

public sealed class RuntimeAgentOrchestrationTests
{
    [Fact]
    public void CtrlRValidatesTrimsPersistsAndRenamesWithoutChangingSessionIdentity()
    {
        using var temp = new TempDir();
        var entry = new AgentRosterEntry(
            "Current", temp.Path, "codex", false, true, "base", "thread-7");
        var rosterPath = Path.Combine(temp.Path, "agents.json");
        using var harness = CreateRenameHarness([entry], persist: snapshot => AgentRoster.Save(snapshot, rosterPath));
        var workspace = Assert.Single(harness.Workspaces);
        var id = workspace.Id;
        harness.Display.Start(WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true));

        Assert.True(harness.Orchestrator.HandleCommand(new InputCommand.OpenSessionRenameDialog()));
        var dialog = Assert.IsType<SessionRenameDialog>(harness.Orchestrator.SessionRenameDialogForTests);
        ReplaceRenameBuffer(harness.Orchestrator, dialog, "  Renamed Session  ");
        Assert.True(harness.Orchestrator.HandleCommand(new InputCommand.CommitDraft()));

        Assert.Null(harness.Orchestrator.SessionRenameDialogForTests);
        Assert.Equal(id, workspace.Id);
        Assert.Equal("Renamed Session", workspace.Name);
        Assert.Equal("Renamed Session", workspace.Descriptor.DisplayName);
        Assert.Equal("thread-7", workspace.Thread);
        Assert.Equal(temp.Path, workspace.Directory);
        Assert.False(workspace.NotesMode);
        Assert.True(workspace.SubscribesToOthers);
        Assert.Contains(harness.Display.LastFrame, row => row.Contains("▸Renamed Session"));
        Assert.DoesNotContain(harness.Display.LastFrame, row => row.Contains("▸Current"));

        var loaded = Assert.Single(AgentRoster.Load(temp.Path, rosterPath)!.Entries);
        Assert.Equal(new AgentRosterEntry(
            "Renamed Session", temp.Path, "codex", false, true, "base", "thread-7"), loaded);
    }

    [Fact]
    public void CtrlREscapeLeavesCurrentAndPersistedNameUnchanged()
    {
        using var temp = new TempDir();
        var entry = new AgentRosterEntry("Current", temp.Path, "codex", false, false, null, "thread-1");
        using var harness = CreateRenameHarness([entry]);

        harness.Orchestrator.HandleCommand(new InputCommand.OpenSessionRenameDialog());
        ReplaceRenameBuffer(harness.Orchestrator, harness.Orchestrator.SessionRenameDialogForTests!, "Changed");
        harness.Orchestrator.HandleCommand(new InputCommand.ClearDraft());

        Assert.Equal("Current", harness.Workspaces[0].Name);
        Assert.Null(harness.Orchestrator.SessionRenameDialogForTests);
        Assert.Empty(harness.Persisted);
    }

    [Fact]
    public void BlankAndDuplicateNamesStayEditableUntilAUniqueNameIsEntered()
    {
        using var temp = new TempDir();
        var entries = new[]
        {
            new AgentRosterEntry("Current", temp.Path, "codex", false, false, null, null),
            new AgentRosterEntry("Other", temp.Path, "claude", false, false, null, null),
        };
        using var harness = CreateRenameHarness(entries);
        harness.Orchestrator.HandleCommand(new InputCommand.OpenSessionRenameDialog());
        var dialog = harness.Orchestrator.SessionRenameDialogForTests!;

        ReplaceRenameBuffer(harness.Orchestrator, dialog, "   ");
        harness.Orchestrator.HandleCommand(new InputCommand.CommitDraft());
        Assert.Contains("cannot be empty", dialog.Error);
        Assert.Same(dialog, harness.Orchestrator.SessionRenameDialogForTests);

        ReplaceRenameBuffer(harness.Orchestrator, dialog, "oThEr");
        harness.Orchestrator.HandleCommand(new InputCommand.CommitDraft());
        Assert.Contains("already exists", dialog.Error);
        Assert.Same(dialog, harness.Orchestrator.SessionRenameDialogForTests);
        Assert.Empty(harness.Persisted);

        ReplaceRenameBuffer(harness.Orchestrator, dialog, "Unique");
        harness.Orchestrator.HandleCommand(new InputCommand.CommitDraft());
        Assert.Equal("Unique", harness.Workspaces[0].Name);
        Assert.Single(harness.Persisted);
    }

    [Fact]
    public void PersistenceFailureKeepsOldNameAndShowsDialogError()
    {
        using var temp = new TempDir();
        var entry = new AgentRosterEntry("Current", temp.Path, "codex", false, false, null, null);
        using var harness = CreateRenameHarness(
            [entry], persist: _ => throw new IOException("agents file is read-only"));
        harness.Display.Start(WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true));
        harness.Orchestrator.HandleCommand(new InputCommand.OpenSessionRenameDialog());
        var dialog = harness.Orchestrator.SessionRenameDialogForTests!;
        ReplaceRenameBuffer(harness.Orchestrator, dialog, "Renamed");

        harness.Orchestrator.HandleCommand(new InputCommand.CommitDraft());

        Assert.Equal("Current", harness.Workspaces[0].Name);
        Assert.Equal("Current", harness.Workspaces[0].Descriptor.DisplayName);
        Assert.Same(dialog, harness.Orchestrator.SessionRenameDialogForTests);
        Assert.Contains("Could not save session name", dialog.Error);
        Assert.Contains(harness.Display.LastFrame, row => row.Contains("Could not save session name"));
        Assert.Empty(harness.Persisted);
    }

    [Fact]
    public void CtrlRDoesNothingWithoutRosterSelectionOrWhileAnotherModalIsOpen()
    {
        using var temp = new TempDir();
        using (var empty = CreateRenameHarness([]))
        {
            empty.Orchestrator.HandleCommand(new InputCommand.OpenSessionRenameDialog());
            Assert.Null(empty.Orchestrator.SessionRenameDialogForTests);
        }

        var entry = new AgentRosterEntry("Current", temp.Path, "codex", false, false, null, null);
        using (var harness = CreateRenameHarness([entry], showRoster: false))
        {
            harness.Orchestrator.HandleCommand(new InputCommand.OpenSessionRenameDialog());
            Assert.Null(harness.Orchestrator.SessionRenameDialogForTests);
        }
        using (var harness = CreateRenameHarness([entry]))
        {
            harness.Display.SelectNextAgent();
            harness.Orchestrator.HandleCommand(new InputCommand.OpenSessionRenameDialog());
            Assert.Null(harness.Orchestrator.SessionRenameDialogForTests);
        }
        using (var harness = CreateRenameHarness(
                   [entry, entry with { Name = "Other", Thread = "thread-2" }]))
        {
            harness.Display.SelectNextAgent();
            harness.Orchestrator.HandleCommand(new InputCommand.OpenSessionRenameDialog());
            Assert.Equal("Other", harness.Orchestrator.SessionRenameDialogForTests?.CurrentName);
        }
        using (var harness = CreateRenameHarness([entry]))
        {
            harness.Orchestrator.HandleCommand(new InputCommand.OpenAgentCreationDialog());
            var picker = harness.Orchestrator.AgentCreationDialogForTests;
            harness.Orchestrator.HandleCommand(new InputCommand.OpenSessionRenameDialog());
            Assert.Same(picker, harness.Orchestrator.AgentCreationDialogForTests);
            Assert.Null(harness.Orchestrator.SessionRenameDialogForTests);
        }
        using (var harness = CreateRenameHarness([entry]))
        {
            harness.Orchestrator.HandleCommand(new InputCommand.OpenSessionRenameDialog());
            var rename = harness.Orchestrator.SessionRenameDialogForTests;
            harness.Orchestrator.HandleCommand(new InputCommand.OpenSessionRenameDialog());
            Assert.Same(rename, harness.Orchestrator.SessionRenameDialogForTests);
        }
    }

    [Fact]
    public void RenamingNotesSessionLeavesModeAndNotesFilePathUnchanged()
    {
        using var temp = new TempDir();
        var entry = new AgentRosterEntry("Notes", temp.Path, null, true, false, null, null);
        using var harness = CreateRenameHarness([entry], notesMode: true);
        var workspace = Assert.Single(harness.Workspaces);
        workspace.PrepareNotes();
        var notesPath = Path.Combine(temp.Path, $"sancho-notes-{DateTime.Now:yyyy-MM-dd}.md");
        harness.Orchestrator.HandleCommand(new InputCommand.OpenSessionRenameDialog());
        ReplaceRenameBuffer(harness.Orchestrator, harness.Orchestrator.SessionRenameDialogForTests!, "Notes Renamed");
        harness.Orchestrator.HandleCommand(new InputCommand.CommitDraft());
        workspace.Notes.TryAppend("still the same file", out _);
        workspace.Notes.Dispose();

        Assert.True(workspace.NotesMode);
        Assert.Equal(temp.Path, workspace.Directory);
        Assert.Equal("Notes Renamed", workspace.Name);
        Assert.Contains("still the same file", File.ReadAllText(notesPath));
    }

    [Fact]
    public void RenamedWorkspaceCanStillBeRemovedByItsPersistedName()
    {
        using var temp = new TempDir();
        var entry = new AgentRosterEntry("Current", temp.Path, "codex", false, false, null, "thread-3");
        using var harness = CreateRenameHarness([entry]);
        harness.Orchestrator.HandleCommand(new InputCommand.OpenSessionRenameDialog());
        ReplaceRenameBuffer(harness.Orchestrator, harness.Orchestrator.SessionRenameDialogForTests!, "Renamed");
        harness.Orchestrator.HandleCommand(new InputCommand.CommitDraft());

        harness.Orchestrator.HandleCommand(new InputCommand.RemoveSelectedAgent());

        Assert.Empty(harness.Orchestrator.Workspaces);
        Assert.Empty(harness.Display.AgentIds);
        Assert.Equal([], harness.Persisted[^1]);
    }

    [Fact]
    public void PinnedCodexSessionWithUnreadableMetadataConstructsFreshService()
    {
        const string unreadableThread = "unreadable-pin";
        var catalog = new AgentCatalog(
            NullLoggerFactory.Instance,
            new AgentLaunchOptions { WorkingDirectory = Directory.GetCurrentDirectory() },
            (_, _) => [new AgentService.SessionSummary(
                unreadableThread, DateTime.UtcNow, null, "preview", AgentService.ResumeClassification.Unknown)]);
        var resolution = catalog.ResolveThread("codex", Directory.GetCurrentDirectory(), unreadableThread);

        var service = catalog.Create("codex", Directory.GetCurrentDirectory(), resolution.SessionId);
        var resumeId = typeof(CodexAgentService)
            .GetField("_resumeSessionId", BindingFlags.Instance | BindingFlags.NonPublic)!
            .GetValue(service);

        Assert.Null(resumeId);
        Assert.IsType<ThreadResolution.PinnedUnavailable>(resolution);
    }

    [Fact]
    public async Task NewAgentAddsAndStartsMultipleWorkspacesAndRestoresTheirRoster()
    {
        using var temp = new TempDir();
        using var display = new Display(
            [], new StringWriter(), () => (80, 24), OutputMode.Plain, () => false, showRoster: true);
        using var runLifetime = new CancellationTokenSource();
        var launchDirectory = temp.Path;
        var created = new List<RuntimeAgentService>();
        var requestedNumbers = new List<int>();
        var rosterPath = Path.Combine(temp.Path, "agents.json");
        (AgentWorkspace Workspace, AgentRosterEntry Entry) CreateRuntimeWorkspace(int number, string? backend, string directory)
        {
            requestedNumbers.Add(number);
            var service = new RuntimeAgentService();
            created.Add(service);
            var workspace = new AgentWorkspace(
                new AgentDescriptor($"worker-{number}", number, $"worker-{number}"),
                service,
                directory,
                notesMode: false,
                subscribesToOthers: false,
                thread: null,
                new StreamMute(),
                new StreamMute(),
                display,
                new AudioLevelMonitor(),
                NoLocalCommands.Instance,
                NullLogger<AgentWorkspace>.Instance,
                NullLogger<LocalLane>.Instance);
            return (workspace, new AgentRosterEntry(
                workspace.Id, directory, backend, false, false, null, null));
        }

        void Persist(IReadOnlyList<AgentRosterEntry> entries) => AgentRoster.Save(entries, rosterPath);

        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [], display, new AudioLevelMonitor(),
            rosterEntries: [], createWorkspace: CreateRuntimeWorkspace, persistRoster: Persist,
            installedBackends: ["codex"], defaultBackend: "codex", launchDirectory: launchDirectory,
            keyboard: new KeyboardInput(available: true));
        orchestrator.PrepareRuntimeAgentTestSeam(runLifetime);

        var secondDirectory = Path.Combine(launchDirectory, "worker-two");
        Directory.CreateDirectory(secondDirectory);
        CreateFromNewAgentAction(orchestrator, directory: launchDirectory);
        await created[0].Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        CreateFromNewAgentAction(orchestrator, directory: secondDirectory);
        await created[1].Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        orchestrator.HandleCommand(new InputCommand.SelectNextAgent());
        Assert.Equal("worker-1", display.SelectedAgentId);
        orchestrator.HandleCommand(new InputCommand.SelectNextAgent());
        Assert.Equal("worker-2", display.SelectedAgentId);
        orchestrator.HandleCommand(new InputCommand.CommitDraft());

        Assert.Equal([1, 2], requestedNumbers);
        Assert.Equal(["worker-1", "worker-2"], orchestrator.Workspaces.Select(workspace => workspace.Id));
        Assert.Equal([launchDirectory, secondDirectory], orchestrator.Workspaces.Select(workspace => workspace.Directory));
        Assert.Equal(2, orchestrator.RuntimeStreamCountForTests);
        Assert.True(orchestrator.RuntimeStreamsForTests.TryRead(out var firstStream));
        Assert.True(orchestrator.RuntimeStreamsForTests.TryRead(out var secondStream));
        Assert.Equal(["worker-1", "worker-2"], new[] { firstStream.AgentId, secondStream.AgentId });
        Assert.All(created, service => Assert.Equal(1, service.RunCalls));

        foreach (var character in "only worker two")
            orchestrator.HandleCommand(new InputCommand.InsertCharacter(character));
        orchestrator.HandleCommand(new InputCommand.CommitDraft());
        await WaitUntilAsync(() => created[1].Sent.Count == 1
            || orchestrator.Workspaces[1].InputQueue.Snapshot().Any(item => item.Text == "only worker two"));

        Assert.Empty(created[0].Sent);
        Assert.True(created[1].Sent.Contains("only worker two")
                    || orchestrator.Workspaces[1].InputQueue.Snapshot()
                        .Any(item => item.Text == "only worker two"));
        Assert.DoesNotContain(
            orchestrator.Workspaces[0].InputQueue.Snapshot(), item => item.Text == "only worker two");

        var restored = AgentRoster.Load(launchDirectory, rosterPath)!;
        Assert.Equal(["worker-1", "worker-2"], restored.Entries.Select(entry => entry.Name));
        Assert.Equal([launchDirectory, secondDirectory], restored.Entries.Select(entry => entry.Directory));
        Assert.All(restored.Entries, entry =>
        {
            Assert.Equal("codex", entry.Backend);
        });

        var sessions = new[]
        {
            new AgentService.SessionSummary("session-2", DateTime.UtcNow, null, "second", AgentService.ResumeClassification.Root),
            new AgentService.SessionSummary("session-1", DateTime.UtcNow, null, "first", AgentService.ResumeClassification.Root),
        };
        var catalog = new AgentCatalog(
            NullLoggerFactory.Instance,
            new AgentLaunchOptions { WorkingDirectory = launchDirectory },
            (_, _) => sessions);
        var resumed = restored.Entries
            .Select(entry => catalog.ResolveThread(entry.Backend!, entry.Directory, entry.Thread).SessionId)
            .ToArray();
        Assert.Equal("session-2", resumed[0]);
        Assert.Equal("session-1", resumed[1]);
        Assert.Equal(2, resumed.Distinct(StringComparer.Ordinal).Count());

        var streamReader = orchestrator.RuntimeStreamsForTests;
        await orchestrator.StopRuntimeAgentTestSeamAsync();
        await streamReader.Completion;
        Assert.All(created, service => Assert.True(service.CancellationObserved));
    }

    [Fact]
    public async Task NotesOpenFailureDoesNotRegisterOrPersistAnAgent()
    {
        using var temp = new TempDir();
        var invalidDirectory = Path.Combine(temp.Path, "not-a-directory");
        File.WriteAllText(invalidDirectory, "file");
        using var output = new StringWriter();
        using var display = new Display(
            [], output, () => (80, 24), OutputMode.Interactive, () => true, showRoster: true);
        display.Start([]);
        using var runLifetime = new CancellationTokenSource();
        var persistCalls = 0;
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [], display, new AudioLevelMonitor(),
            rosterEntries: [],
            createWorkspace: (number, backend, directory) =>
            {
                var workspace = new AgentWorkspace(
                    new AgentDescriptor($"notes-{number}", number, $"notes-{number}"),
                    null,
                    directory,
                    notesMode: true,
                    subscribesToOthers: false,
                    thread: null,
                    new StreamMute(),
                    new StreamMute(),
                    display,
                    new AudioLevelMonitor(),
                    NoLocalCommands.Instance,
                    NullLogger<AgentWorkspace>.Instance,
                    NullLogger<LocalLane>.Instance);
                return (workspace, new AgentRosterEntry(
                    workspace.Id, directory, null, true, false, null, null));
            },
            persistRoster: _ => persistCalls++,
            keyboard: new KeyboardInput(available: true),
            installedBackends: ["codex"], defaultBackend: "codex", launchDirectory: invalidDirectory,
            pickerDirectoryExists: _ => true, pickerGetDirectories: _ => []);
        orchestrator.PrepareRuntimeAgentTestSeam(runLifetime);

        CreateFromNewAgentAction(orchestrator);

        Assert.Empty(orchestrator.Workspaces);
        Assert.Empty(display.AgentIds);
        Assert.Equal(0, persistCalls);
        Assert.Equal(0, orchestrator.RuntimeStreamCountForTests);
        Assert.Contains("Could not create agent", orchestrator.AgentCreationDialogForTests?.Error);
        Assert.Contains(display.LastFrame, row => row.Contains("Could not create agent"));

        await orchestrator.StopRuntimeAgentTestSeamAsync();
    }

    [Fact]
    public async Task PersistenceFailureRestoresPreviousRosterWithoutRegisteringAgent()
    {
        using var temp = new TempDir();
        using var display = new Display(
            [], new StringWriter(), () => (80, 24), OutputMode.Plain, () => false, showRoster: true);
        using var runLifetime = new CancellationTokenSource();
        var rosterPath = Path.Combine(temp.Path, "agents.json");
        var persistCalls = 0;
        var service = new RuntimeAgentService();
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [], display, new AudioLevelMonitor(),
            rosterEntries: [],
            createWorkspace: (number, backend, directory) =>
            {
                var workspace = new AgentWorkspace(
                    new AgentDescriptor($"worker-{number}", number, $"worker-{number}"),
                    service,
                    temp.Path,
                    notesMode: false,
                    subscribesToOthers: false,
                    thread: null,
                    new StreamMute(),
                    new StreamMute(),
                    display,
                    new AudioLevelMonitor(),
                    NoLocalCommands.Instance,
                    NullLogger<AgentWorkspace>.Instance,
                    NullLogger<LocalLane>.Instance);
                return (workspace, new AgentRosterEntry(
                    workspace.Id, temp.Path, "codex", false, false, null, null));
            },
            persistRoster: entries =>
            {
                AgentRoster.Save(entries, rosterPath);
                if (Interlocked.Increment(ref persistCalls) == 1)
                    throw new IOException("simulated post-write failure");
            },
            keyboard: new KeyboardInput(available: true),
            installedBackends: ["codex"], defaultBackend: "codex", launchDirectory: temp.Path);
        orchestrator.PrepareRuntimeAgentTestSeam(runLifetime);

        CreateFromNewAgentAction(orchestrator);

        Assert.Empty(orchestrator.Workspaces);
        Assert.Empty(display.AgentIds);
        Assert.Equal(2, persistCalls); // failed write plus restoration of the previous empty roster
        Assert.Null(AgentRoster.Load(temp.Path, rosterPath));
        Assert.Equal(0, orchestrator.RuntimeStreamCountForTests);
        Assert.False(service.Started.Task.IsCompleted);

        await orchestrator.StopRuntimeAgentTestSeamAsync();
    }

    [Fact]
    public async Task StreamRegistrationFailureRollsBackPersistedRosterAndPane()
    {
        using var temp = new TempDir();
        using var display = new Display(
            [], new StringWriter(), () => (80, 24), OutputMode.Plain, () => false, showRoster: true);
        using var runLifetime = new CancellationTokenSource();
        var rosterPath = Path.Combine(temp.Path, "agents.json");
        var persistCalls = 0;
        var service = new RuntimeAgentService();
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [], display, new AudioLevelMonitor(),
            rosterEntries: [],
            createWorkspace: (number, backend, directory) =>
            {
                var workspace = new AgentWorkspace(
                    new AgentDescriptor($"worker-{number}", number, $"worker-{number}"),
                    service,
                    temp.Path,
                    notesMode: false,
                    subscribesToOthers: false,
                    thread: null,
                    new StreamMute(),
                    new StreamMute(),
                    display,
                    new AudioLevelMonitor(),
                    NoLocalCommands.Instance,
                    NullLogger<AgentWorkspace>.Instance,
                    NullLogger<LocalLane>.Instance);
                return (workspace, new AgentRosterEntry(
                    workspace.Id, temp.Path, "codex", false, false, null, null));
            },
            persistRoster: entries =>
            {
                AgentRoster.Save(entries, rosterPath);
                Interlocked.Increment(ref persistCalls);
            },
            keyboard: new KeyboardInput(available: true),
            installedBackends: ["codex"], defaultBackend: "codex", launchDirectory: temp.Path);
        orchestrator.PrepareRuntimeAgentTestSeam(runLifetime);
        orchestrator.CompleteRuntimeRegistrationsForTests();

        CreateFromNewAgentAction(orchestrator);

        Assert.Empty(orchestrator.Workspaces);
        Assert.Empty(display.AgentIds);
        Assert.Equal(2, persistCalls);
        Assert.Null(AgentRoster.Load(temp.Path, rosterPath));
        Assert.Equal(0, orchestrator.RuntimeStreamCountForTests);
        Assert.False(orchestrator.RuntimeStreamsForTests.TryRead(out _));
        Assert.False(service.Started.Task.IsCompleted);

        await orchestrator.StopRuntimeAgentTestSeamAsync();
    }

    [Fact]
    public async Task DuplicateIdentityDoesNotPersistOrRegisterStreams()
    {
        using var temp = new TempDir();
        var descriptor = new AgentDescriptor("existing", 1, "existing");
        using var display = new Display(
            [descriptor], new StringWriter(), () => (80, 24), OutputMode.Plain, () => false, showRoster: true);
        using var runLifetime = new CancellationTokenSource();
        var launchDirectory = temp.Path;
        var newDirectory = Path.Combine(temp.Path, "new-agent");
        Directory.CreateDirectory(newDirectory);
        var existingEntry = new AgentRosterEntry("existing", launchDirectory, "codex", false, false, null, null);
        var persistSnapshots = new List<string[]>();
        var initialWorkspace = OrchestratorTestSeams.CreateWorkspace(
            CliArgs.Parse([]), null, display, new AudioLevelMonitor(), null,
            new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance),
            directory: launchDirectory, id: "existing", displayName: "existing");
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [initialWorkspace], display, new AudioLevelMonitor(),
            rosterEntries: [existingEntry],
            createWorkspace: (number, backend, directory) =>
            {
                var workspace = new AgentWorkspace(
                    descriptor,
                    null,
                    directory,
                    notesMode: false,
                    subscribesToOthers: false,
                    thread: null,
                    new StreamMute(),
                    new StreamMute(),
                    display,
                    new AudioLevelMonitor(),
                    NoLocalCommands.Instance,
                    NullLogger<AgentWorkspace>.Instance,
                    NullLogger<LocalLane>.Instance);
                return (workspace, new AgentRosterEntry(
                    "existing", directory, backend, false, false, null, null));
            },
            persistRoster: entries => persistSnapshots.Add(entries.Select(entry => entry.Name).ToArray()),
            keyboard: new KeyboardInput(available: true),
            installedBackends: ["codex"], defaultBackend: "codex", launchDirectory: launchDirectory);
        orchestrator.PrepareRuntimeAgentTestSeam(runLifetime);

        orchestrator.HandleCommand(new InputCommand.OpenAgentCreationDialog());
        orchestrator.HandleCommand(new InputCommand.Scroll(
            ScrollTarget.Chat, ScrollUnit.Line, ScrollDirection.Newer));
        OpenDialogAndChoose(orchestrator, newDirectory);

        Assert.Equal(["existing"], display.AgentIds);
        Assert.Equal(["existing"], orchestrator.Workspaces.Select(workspace => workspace.Id));
        Assert.Empty(persistSnapshots);
        Assert.Equal(0, orchestrator.RuntimeStreamCountForTests);
        Assert.False(orchestrator.RuntimeStreamsForTests.TryRead(out _));

        await orchestrator.StopRuntimeAgentTestSeamAsync();
    }

    [Fact]
    public async Task PickerChoiceReachesWorkspaceAndPersistsDifferentBackendAndDirectory()
    {
        using var temp = new TempDir();
        var otherDirectory = Path.Combine(temp.Path, "other-project");
        var enterChildDirectory = Path.Combine(temp.Path, "enter-child");
        Directory.CreateDirectory(otherDirectory);
        Directory.CreateDirectory(enterChildDirectory);
        using var output = new StringWriter();
        using var display = new Display(
            [], output, () => (80, 24), OutputMode.Interactive, () => true, showRoster: true);
        display.Start([]);
        using var runLifetime = new CancellationTokenSource();
        var requested = new List<(string? Backend, string Directory)>();
        var persisted = new List<AgentRosterEntry[]>();
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [], display, new AudioLevelMonitor(),
            createWorkspace: (number, backend, directory) =>
            {
                requested.Add((backend, directory));
                var workspace = new AgentWorkspace(
                    new AgentDescriptor($"picker-{number}", number, $"picker-{number}"),
                    new RuntimeAgentService(),
                    directory,
                    notesMode: false,
                    subscribesToOthers: false,
                    thread: null,
                    new StreamMute(),
                    new StreamMute(),
                    display,
                    new AudioLevelMonitor(),
                    NoLocalCommands.Instance,
                    NullLogger<AgentWorkspace>.Instance,
                    NullLogger<LocalLane>.Instance);
                return (workspace, new AgentRosterEntry(
                    workspace.Id, directory, backend, false, false, null, null));
            },
            persistRoster: entries => persisted.Add(entries.ToArray()),
            keyboard: new KeyboardInput(available: true),
            installedBackends: ["codex", "claude"],
            defaultBackend: "codex",
            launchDirectory: temp.Path);
        orchestrator.PrepareRuntimeAgentTestSeam(runLifetime);

        CreateFromNewAgentAction(orchestrator, directory: temp.Path);
        Assert.Null(orchestrator.AgentCreationDialogForTests);
        CreateFromNewAgentAction(orchestrator, directory: otherDirectory, backend: "claude");
        Assert.Null(orchestrator.AgentCreationDialogForTests);

        orchestrator.HandleCommand(new InputCommand.OpenAgentCreationDialog());
        SendKey(orchestrator, ConsoleKey.Enter, '\r');
        var dialog = orchestrator.AgentCreationDialogForTests
            ?? throw new InvalidOperationException("The directory picker did not open.");
        var childIndex = dialog.DirectoryRows.ToList().FindIndex(row => row.Path is { } path
            && AgentCreationDialog.DirectoriesEqual(path, enterChildDirectory));
        Assert.True(childIndex > 0);
        while (dialog.SelectedIndex < childIndex)
        {
            SendKey(orchestrator, ConsoleKey.DownArrow);
            dialog = orchestrator.AgentCreationDialogForTests!;
        }

        Assert.Contains(display.LastFrame, row => row.Contains("▸ enter-child"));
        SendKey(orchestrator, ConsoleKey.Enter, '\r');

        Assert.Null(orchestrator.AgentCreationDialogForTests);
        Assert.Equal(("codex", enterChildDirectory), requested[^1]);
        Assert.Equal(enterChildDirectory, persisted[^1].Single(entry => entry.Name == "picker-3").Directory);

        Assert.Equal([("codex", temp.Path), ("claude", otherDirectory), ("codex", enterChildDirectory)], requested);
        Assert.Equal("claude", Assert.Single(persisted[^1], entry => entry.Name == "picker-2").Backend);
        Assert.Equal(otherDirectory, persisted[^1].Single(entry => entry.Name == "picker-2").Directory);
        await orchestrator.StopRuntimeAgentTestSeamAsync();
    }

    [Fact]
    public async Task NotesModeNewAgentSkipsBackendPickerAndCreatesNotesWorkspace()
    {
        using var temp = new TempDir();
        var firstDirectory = Path.Combine(temp.Path, "notes-one");
        var secondDirectory = Path.Combine(temp.Path, "notes-two");
        Directory.CreateDirectory(firstDirectory);
        Directory.CreateDirectory(secondDirectory);
        using var display = new Display(
            [], new StringWriter(), () => (80, 24), OutputMode.Plain, () => false, showRoster: true);
        using var runLifetime = new CancellationTokenSource();
        var requests = new List<string?>();
        var persisted = new List<AgentRosterEntry[]>();
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse(["--notes"]), [], display, new AudioLevelMonitor(),
            createWorkspace: (number, backend, directory) =>
            {
                requests.Add(backend);
                var name = $"notes-{number}";
                var workspace = new AgentWorkspace(
                    new AgentDescriptor(name, number, name),
                    null,
                    directory,
                    notesMode: true,
                    subscribesToOthers: false,
                    thread: null,
                    new StreamMute(),
                    new StreamMute(),
                    display,
                    new AudioLevelMonitor(),
                    NoLocalCommands.Instance,
                    NullLogger<AgentWorkspace>.Instance,
                    NullLogger<LocalLane>.Instance);
                return (workspace, new AgentRosterEntry(
                    name, directory, backend, true, false, null, null));
            },
            persistRoster: entries => persisted.Add(entries.ToArray()),
            keyboard: new KeyboardInput(available: true),
            installedBackends: ["codex"],
            defaultBackend: "codex",
            launchDirectory: temp.Path);
        orchestrator.PrepareRuntimeAgentTestSeam(runLifetime);

        CreateFromNewAgentAction(orchestrator, directory: firstDirectory);
        Assert.Equal([firstDirectory], orchestrator.Workspaces.Select(workspace => workspace.Directory));
        Assert.True(orchestrator.Workspaces[0].NotesMode);
        Assert.Equal([null], requests);
        Assert.Equal(firstDirectory, Assert.Single(persisted).Single().Directory);
        Assert.True(persisted[0][0].Notes);
        Assert.Null(persisted[0][0].Backend);

        CreateFromNewAgentAction(orchestrator, directory: secondDirectory);
        Assert.Equal([null, null], requests);
        Assert.Equal([firstDirectory, secondDirectory], persisted[^1].Select(entry => entry.Directory));
        Assert.All(orchestrator.Workspaces, workspace => Assert.True(workspace.NotesMode));

        orchestrator.HandleCommand(new InputCommand.OpenAgentCreationDialog());
        orchestrator.HandleCommand(new InputCommand.CommitDraft());
        Assert.Equal(AgentCreationStage.Directory, orchestrator.AgentCreationDialogForTests?.Stage);
        orchestrator.HandleCommand(new InputCommand.ClearDraft());
        Assert.Null(orchestrator.AgentCreationDialogForTests);
        Assert.Equal(2, requests.Count);
        Assert.Equal(2, persisted[^1].Length);
        await orchestrator.StopRuntimeAgentTestSeamAsync();
    }

    [Fact]
    public async Task CancellingBackendPickerHasNoRuntimeOrPersistenceEffects()
    {
        using var temp = new TempDir();
        using var display = new Display(
            [], new StringWriter(), () => (80, 24), OutputMode.Plain, () => false, showRoster: true);
        using var runLifetime = new CancellationTokenSource();
        var factoryCalls = 0;
        var persistCalls = 0;
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [], display, new AudioLevelMonitor(),
            createWorkspace: (_, backend, directory) =>
            {
                factoryCalls++;
                throw new InvalidOperationException("Should not create after cancel.");
            },
            persistRoster: _ => persistCalls++,
            keyboard: new KeyboardInput(available: true),
            installedBackends: ["codex"], defaultBackend: "codex", launchDirectory: temp.Path);
        orchestrator.PrepareRuntimeAgentTestSeam(runLifetime);

        orchestrator.HandleCommand(new InputCommand.OpenAgentCreationDialog());
        orchestrator.HandleCommand(new InputCommand.CommitDraft());
        orchestrator.HandleCommand(new InputCommand.ClearDraft());

        Assert.Null(orchestrator.AgentCreationDialogForTests);
        Assert.Empty(orchestrator.Workspaces);
        Assert.Empty(display.AgentIds);
        Assert.Equal(0, factoryCalls);
        Assert.Equal(0, persistCalls);
        Assert.Equal(0, orchestrator.RuntimeStreamCountForTests);
        await orchestrator.StopRuntimeAgentTestSeamAsync();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task EnterKeepsPickerOpenForOccupiedCurrentOrChildDirectory(bool chooseChild)
    {
        using var temp = new TempDir();
        var occupiedChild = Path.Combine(temp.Path, "occupied-child");
        Directory.CreateDirectory(occupiedChild);
        using var output = new StringWriter();
        var descriptor = new AgentDescriptor("existing", 1, "existing");
        using var display = new Display(
            [descriptor], output, () => (80, 24), OutputMode.Interactive, () => true, showRoster: true);
        display.Start([]);
        var existing = OrchestratorTestSeams.CreateWorkspace(
            CliArgs.Parse([]), null, display, new AudioLevelMonitor(), null,
            new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance),
            directory: chooseChild ? occupiedChild : temp.Path, id: descriptor.Id);
        var createCalls = 0;
        var persistCalls = 0;
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [existing], display, new AudioLevelMonitor(),
            rosterEntries: [new AgentRosterEntry(
                descriptor.Id, existing.Directory, "codex", false, false, null, null)],
            createWorkspace: (_, _, _) =>
            {
                createCalls++;
                throw new InvalidOperationException("Occupied directory must not reach creation.");
            },
            persistRoster: _ => persistCalls++,
            installedBackends: ["codex"], defaultBackend: "codex", launchDirectory: temp.Path,
            pickerGetDirectories: _ => [occupiedChild]);
        orchestrator.PrepareRuntimeAgentTestSeam(new CancellationTokenSource());

        orchestrator.HandleCommand(new InputCommand.OpenAgentCreationDialog());
        SendKey(orchestrator, ConsoleKey.Enter, '\r');
        if (chooseChild)
        {
            SendKey(orchestrator, ConsoleKey.DownArrow);
            SendKey(orchestrator, ConsoleKey.Enter, '\r');
        }
        else
            SendKey(orchestrator, ConsoleKey.Enter, '\r');

        Assert.NotNull(orchestrator.AgentCreationDialogForTests);
        Assert.Contains("already assigned", orchestrator.AgentCreationDialogForTests!.Error);
        Assert.Contains(display.LastFrame, row => row.Contains("already assigned"));
        Assert.Equal(0, createCalls);
        Assert.Equal(0, persistCalls);
        Assert.Single(orchestrator.Workspaces);

        await orchestrator.StopRuntimeAgentTestSeamAsync();
    }

    [Fact]
    public async Task ControlDeletePersistsAndRemovesSelectedWorkspaceIncludingFinalAgent()
    {
        using var temp = new TempDir();
        var firstDescriptor = new AgentDescriptor("first", 1, "first");
        var secondDescriptor = new AgentDescriptor("second", 2, "second");
        using var display = new Display(
            [firstDescriptor, secondDescriptor], new StringWriter(), () => (80, 24),
            OutputMode.Plain, () => false, showRoster: true);
        using var runLifetime = new CancellationTokenSource();
        var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
        var firstService = new RuntimeAgentService();
        var secondService = new RuntimeAgentService();
        var workspaces = new[]
        {
            OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse([]), firstService, display, new AudioLevelMonitor(), null, factory,
                directory: temp.Path, id: firstDescriptor.Id, number: 1),
            OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse([]), secondService, display, new AudioLevelMonitor(), null, factory,
                directory: temp.Path, id: secondDescriptor.Id, number: 2),
        };
        var entries = new[]
        {
            new AgentRosterEntry("first", temp.Path, "codex", false, false, null, null),
            new AgentRosterEntry("second", temp.Path, "codex", false, false, null, null),
        };
        var persisted = new List<string[]>();
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), workspaces, display, new AudioLevelMonitor(),
            rosterEntries: entries,
            persistRoster: snapshot => persisted.Add(snapshot.Select(entry => entry.Name).ToArray()));
        orchestrator.PrepareRuntimeAgentTestSeam(runLifetime);
        foreach (var workspace in workspaces)
            orchestrator.StartRuntimeWorkspaceForTests(workspace);
        await Task.WhenAll(
            firstService.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken),
            secondService.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Equal(2, orchestrator.RuntimeStreamCountForTests);

        display.SelectNextAgent();
        display.SelectNextAgent();
        orchestrator.HandleCommand(new InputCommand.RemoveSelectedAgent());
        Assert.Empty(persisted);
        Assert.Equal(2, orchestrator.Workspaces.Count);
        display.SelectAgent("first");

        Assert.True(orchestrator.HandleCommand(new InputCommand.RemoveSelectedAgent()));
        Assert.Equal(["second"], display.AgentIds);
        Assert.Equal("second", display.SelectedAgentId);
        Assert.Equal(["second"], orchestrator.Workspaces.Select(workspace => workspace.Id));
        Assert.Equal(["second"], persisted[^1]);
        Assert.True(firstService.CancellationObserved);
        Assert.False(secondService.CancellationObserved);
        Assert.Equal(1, orchestrator.RuntimeStreamCountForTests);

        Assert.True(orchestrator.HandleCommand(new InputCommand.RemoveSelectedAgent()));
        Assert.Empty(display.AgentIds);
        Assert.Equal("", display.SelectedAgentId);
        Assert.Empty(orchestrator.Workspaces);
        Assert.Empty(persisted[^1]);
        Assert.True(secondService.CancellationObserved);
        Assert.Equal(0, orchestrator.RuntimeStreamCountForTests);
        Assert.True(orchestrator.HandleCommand(new InputCommand.RemoveSelectedAgent()));
        Assert.Equal(2, persisted.Count);

        await orchestrator.StopRuntimeAgentTestSeamAsync();
    }

    [Fact]
    public void ControlDeleteDoesNothingWhileThePickerIsOpen()
    {
        using var temp = new TempDir();
        using var display = new Display(
            [], new StringWriter(), () => (80, 24), OutputMode.Plain, () => false, showRoster: true);
        var persistCalls = 0;
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [], display, new AudioLevelMonitor(),
            persistRoster: _ => persistCalls++, installedBackends: ["codex"],
            defaultBackend: "codex", launchDirectory: temp.Path);

        orchestrator.HandleCommand(new InputCommand.OpenAgentCreationDialog());
        var dialog = orchestrator.AgentCreationDialogForTests;
        orchestrator.HandleCommand(new InputCommand.RemoveSelectedAgent());

        Assert.Same(dialog, orchestrator.AgentCreationDialogForTests);
        Assert.Equal(0, persistCalls);
    }

    [Fact]
    public async Task ControlDeletePersistenceFailureKeepsTheWorkspaceAndPane()
    {
        using var temp = new TempDir();
        var descriptor = new AgentDescriptor("first", 1, "first");
        using var display = new Display(
            [descriptor], new StringWriter(), () => (80, 24), OutputMode.Plain, () => false, showRoster: true);
        using var runLifetime = new CancellationTokenSource();
        var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
        var workspace = OrchestratorTestSeams.CreateWorkspace(
            CliArgs.Parse([]), null, display, new AudioLevelMonitor(), null, factory,
            directory: temp.Path, id: descriptor.Id);
        var entry = new AgentRosterEntry("first", temp.Path, "codex", false, false, null, null);
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [workspace], display, new AudioLevelMonitor(),
            rosterEntries: [entry],
            persistRoster: _ => throw new IOException("roster is read-only"));
        orchestrator.PrepareRuntimeAgentTestSeam(runLifetime);

        Assert.True(orchestrator.HandleCommand(new InputCommand.RemoveSelectedAgent()));

        Assert.Equal(["first"], display.AgentIds);
        Assert.Equal(["first"], orchestrator.Workspaces.Select(item => item.Id));
        Assert.Contains(display.History.Lines, line => line.Text.Contains("Could not remove agent"));
        await orchestrator.StopRuntimeAgentTestSeamAsync();
    }

    private static void CreateFromNewAgentAction(
        Orchestrator orchestrator,
        string? directory = null,
        string? backend = null)
    {
        orchestrator.HandleCommand(new InputCommand.OpenAgentCreationDialog());
        OpenDialogAndChoose(orchestrator, directory, backend);
    }

    private static RenameHarness CreateRenameHarness(
        IReadOnlyList<AgentRosterEntry> entries,
        Action<IReadOnlyList<AgentRosterEntry>>? persist = null,
        bool notesMode = false,
        bool showRoster = true)
    {
        var cliArgs = notesMode
            ? CliArgs.Parse(["--notes"])
            : entries.Any(entry => entry.Others) ? CliArgs.Parse(["--meeting"]) : CliArgs.Parse([]);
        var display = new Display(
            entries.Select((entry, index) => new AgentDescriptor(
                $"runtime-{index + 1}", index + 1, entry.Name)).ToArray(),
            new StringWriter(), () => (80, 24), OutputMode.Interactive, () => true,
            showRoster: showRoster);
        var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
        var workspaces = entries.Select((entry, index) => OrchestratorTestSeams.CreateWorkspace(
            cliArgs, null, display, new AudioLevelMonitor(), null, factory,
            directory: entry.Directory, id: $"runtime-{index + 1}", number: index + 1,
            displayName: entry.Name, thread: entry.Thread)).ToArray();
        var persisted = new List<AgentRosterEntry[]>();
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, cliArgs, workspaces, display, new AudioLevelMonitor(),
            rosterEntries: entries,
            persistRoster: snapshot =>
            {
                persist?.Invoke(snapshot);
                persisted.Add(snapshot.ToArray());
            },
            installedBackends: ["codex"], defaultBackend: "codex",
            launchDirectory: entries.FirstOrDefault()?.Directory ?? Directory.GetCurrentDirectory());
        return new RenameHarness(orchestrator, display, workspaces, persisted);
    }

    private static void ReplaceRenameBuffer(
        Orchestrator orchestrator, SessionRenameDialog dialog, string value)
    {
        while (dialog.Buffer.Length > 0)
            orchestrator.HandleCommand(new InputCommand.RemoveLastCharacter());
        foreach (var character in value)
            orchestrator.HandleCommand(new InputCommand.InsertCharacter(character));
    }

    private sealed class RenameHarness(
        Orchestrator orchestrator,
        Display display,
        IReadOnlyList<AgentWorkspace> workspaces,
        List<AgentRosterEntry[]> persisted) : IDisposable
    {
        internal Orchestrator Orchestrator { get; } = orchestrator;
        internal Display Display { get; } = display;
        internal IReadOnlyList<AgentWorkspace> Workspaces { get; } = workspaces;
        internal List<AgentRosterEntry[]> Persisted { get; } = persisted;

        public void Dispose()
        {
            foreach (var workspace in Orchestrator.Workspaces)
                workspace.Dispose();
            Display.Dispose();
        }
    }

    private static void OpenDialogAndChoose(Orchestrator orchestrator, string? directory, string? backend = null)
    {
        var dialog = orchestrator.AgentCreationDialogForTests
            ?? throw new InvalidOperationException("The New Agent picker did not open.");
        if (dialog.Stage == AgentCreationStage.Backend)
        {
            var backendIndex = backend is null
                ? Array.IndexOf(dialog.Backends.ToArray(), dialog.SelectedBackend)
                : Array.IndexOf(dialog.Backends.ToArray(), backend);
            if (backendIndex < 0)
                throw new InvalidOperationException($"Backend '{backend}' is not in the picker.");
            while (dialog.SelectedIndex < backendIndex)
            {
                SendKey(orchestrator, ConsoleKey.DownArrow);
                dialog = orchestrator.AgentCreationDialogForTests!;
            }
            while (dialog.SelectedIndex > backendIndex)
            {
                SendKey(orchestrator, ConsoleKey.UpArrow);
                dialog = orchestrator.AgentCreationDialogForTests!;
            }

            SendKey(orchestrator, ConsoleKey.Enter, '\r');
            dialog = orchestrator.AgentCreationDialogForTests
                ?? throw new InvalidOperationException("The directory picker did not open.");
        }
        if (directory is not null)
        {
            while (!AgentCreationDialog.DirectoriesEqual(dialog.CurrentDirectory, directory))
            {
                var relative = Path.GetRelativePath(dialog.CurrentDirectory, directory);
                var parentStep = relative == ".."
                    || relative.StartsWith(".." + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                    || relative.StartsWith(".." + Path.AltDirectorySeparatorChar, StringComparison.Ordinal);
                var desiredPath = parentStep
                    ? Directory.GetParent(dialog.CurrentDirectory)?.FullName
                    : Path.Combine(dialog.CurrentDirectory,
                        relative.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)[0]);
                if (desiredPath is null)
                    throw new InvalidOperationException($"Could not navigate to '{directory}'.");

                if (parentStep)
                {
                    SendKey(orchestrator, ConsoleKey.LeftArrow);
                    dialog = orchestrator.AgentCreationDialogForTests!;
                    continue;
                }

                var rowIndex = dialog.DirectoryRows.ToList().FindIndex(row => row.Path is { } path
                    && AgentCreationDialog.DirectoriesEqual(path, desiredPath));
                if (rowIndex < 0)
                    throw new InvalidOperationException($"Picker path '{desiredPath}' was not listed.");
                while (dialog.SelectedIndex < rowIndex)
                {
                    SendKey(orchestrator, ConsoleKey.DownArrow);
                    dialog = orchestrator.AgentCreationDialogForTests!;
                }
                while (dialog.SelectedIndex > rowIndex)
                {
                    SendKey(orchestrator, ConsoleKey.UpArrow);
                    dialog = orchestrator.AgentCreationDialogForTests!;
                }

                SendKey(orchestrator, ConsoleKey.RightArrow);
                dialog = orchestrator.AgentCreationDialogForTests!;
            }
        }

        while (dialog.SelectedIndex > 0)
        {
            SendKey(orchestrator, ConsoleKey.UpArrow);
            dialog = orchestrator.AgentCreationDialogForTests!;
        }
        SendKey(orchestrator, ConsoleKey.Enter, '\r');
    }

    private static void SendKey(Orchestrator orchestrator, ConsoleKey key, char character = '\0')
        => orchestrator.HandleCommand(KeyBindings.Map(new ConsoleKeyInfo(character, key, false, false, false)));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(
            timeout.Token, TestContext.Current.CancellationToken);
        while (!condition())
            await Task.Delay(1, linked.Token);
    }

    private sealed class TempDir : IDisposable
    {
        internal TempDir()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sancho-runtime-agent-" + Guid.NewGuid());
            Directory.CreateDirectory(Path);
        }

        internal string Path { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class RuntimeAgentService : AgentService
    {
        private readonly object _gate = new();
        private readonly List<string> _sent = [];

        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal IReadOnlyList<string> Sent { get { lock (_gate) return _sent.ToArray(); } }
        internal int RunCalls { get; private set; }
        internal bool CancellationObserved { get; private set; }

        public override bool ContinueSession => false;
        public override bool Interrupt() => false;
        public override void VerifyAvailable() { }
        public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) => [];
        public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages() => [];

        public override void Send(string sentence)
        {
            lock (_gate)
                _sent.Add(sentence);
        }

        public override async IAsyncEnumerable<AgentEvent> RunAsync(
            [EnumeratorCancellation] CancellationToken ct = default)
        {
            RunCalls++;
            Started.TrySetResult();
            yield return AgentEvent.Ready.Instance;
            try
            {
                await Task.Delay(Timeout.Infinite, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                CancellationObserved = true;
            }
        }
    }
}
