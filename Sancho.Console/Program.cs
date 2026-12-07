using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Diagnostics;
using System.Text;
using Sancho.Console;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Config;
using Sancho.Console.LocalCommands;
using Sancho.Console.Orchestration;
using Sancho.Console.Agents;
using Sancho.Console.Transcription;
using Serilog;
using Spectre.Console;
// Display is in the root namespace

// Unicode output: Windows consoles default to a legacy codepage and render
// sancho's emoji/box-drawing UI as '?'. UTF-8 also keeps redirected output
// decodable.
try
{
    Console.OutputEncoding = Encoding.UTF8;
}
catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
{
    // headless environment that can't change its encoding — degrade gracefully
}

// sherpa-onnx's native logger writes INFO noise to stderr; it reads the
// level once at first use, so set it here, before any sherpa code runs.
// WARNING keeps real errors. (The LOGE "Creating a resampler" message is
// avoided structurally: LocalTranscriptionService feeds the model its
// native 16 kHz, so sherpa never builds a resampler.)
Environment.SetEnvironmentVariable("SHERPA_ONNX_LOG_LEVEL", "WARNING");

// ── CLI surface: help, version, and config don't need any services ──
CliArgs cliArgs;
try
{
    cliArgs = CliArgs.Parse(args);
}
catch (UsageError ex)
{
    AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
    AnsiConsole.MarkupLine("[grey]Run 'sancho --help' for usage.[/]");
    return 2;
}

if (cliArgs.ShowHelp)
{
    AnsiConsole.Write(HelpText.Render(cliArgs.HelpCommandPath));
    return 0;
}

if (cliArgs.ShowVersion)
{
    AnsiConsole.MarkupLine(HelpText.Version);
    return 0;
}

if (cliArgs.Command is "config")
{
    try
    {
        return ConfigCommand.Handle(cliArgs.CommandArgs);
    }
    catch (Exception ex) when (ex is UsageError or ConfigException)
    {
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
        return 2;
    }
}

/// <summary>
/// Resolves the global default agent CLI, with precedence
/// <c>--agent</c> flag &gt; config file &gt; first-run PATH discovery.
/// Discovery: exactly one installed CLI is picked and persisted to the
/// config; several prompt the user with a selector (like the microphone
/// picker); none fails with install hints. A roster with no backend inherits
/// this one value, so detection runs once for the process. Returns
/// <c>null</c> on fatal failure.
/// </summary>
static string? ResolveAgent(CliArgs cliArgs, SanchoConfig stored)
{
    var explicitName = (cliArgs.Agent ?? stored.Agent)?.ToLowerInvariant();
    if (explicitName is not null)
    {
        if (!AgentCatalog.IsKnownBackend(explicitName))
        {
            AnsiConsole.MarkupLine($"[red]Agent '{explicitName}' is not supported yet. Use 'claude', 'cursor', 'hermes', 'codex' or 'dummy'.[/]");
            return null;
        }
        return explicitName;
    }

    if (cliArgs.Notes)
        return null; // notes mode never involves an agent

    var available = AgentDetector.Supported
        .Where(a => a.Name switch
        {
            "cursor" => CursorAgentService.IsInstalled(),
            "codex" => CodexAgentService.IsInstalled(),
            _ => AgentDetector.IsOnPath(a.Executable)
        })
        .ToList();

    switch (available.Count)
    {
        case 0:
            AnsiConsole.MarkupLine("[red]No agent CLI found on your PATH. Install one, then run Sancho again:[/]");
            foreach (var a in AgentDetector.Supported)
                AnsiConsole.MarkupLine($"  [grey]{a.Name,-8}{Markup.Escape(a.InstallHint)}[/]");
            return null;

        case 1:
        {
            var only = available[0];
            ConfigStore.Save(stored with { Agent = only.Name });
            AnsiConsole.MarkupLine(
                $"[grey]No agent configured — found {only.Name}; using it. " +
                "Change it with 'sancho config set agent <name>'.[/]");
            return only.Name;
        }

        default:
        {
            var chosen = AnsiConsole.Prompt(
                new SelectionPrompt<(string Name, string Executable, string InstallHint)>()
                    .Title("Multiple agents found — choose the one to use")
                    .UseConverter(a => $"{a.Name}  ({Markup.Escape(a.InstallHint)})")
                    .AddChoices(available));
            ConfigStore.Save(stored with { Agent = chosen.Name });
            AnsiConsole.MarkupLine(
                $"[grey]Saved 'agent: {chosen.Name}' — change it with 'sancho config set agent <name>'.[/]");
            return chosen.Name;
        }
    }
}

// ── Run path ───────────────────────────────────────────────────────

async Task<int> Run()
{
    string targetDir;
    try
    {
        targetDir = cliArgs.ResolveWorkingDirectory();
    }
    catch (UsageError ex)
    {
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
        return 2;
    }

    // ── Resolve configuration (defaults < ~/.sancho/config.json < flags) ──
    var stored = ConfigStore.Load();
    var interactiveRun = !System.Console.IsInputRedirected
        && !System.Console.IsOutputRedirected
        && WorkspaceView.IsTerminalAnsiCapable();

    // The whisper model size: config key or --model flag; small is the default.
    var modelName = (cliArgs.Model ?? stored.Model ?? WhisperModels.DefaultSize).ToLowerInvariant();
    var whisperSpec = WhisperModels.TryGet(modelName);
    if (whisperSpec is null)
    {
        AnsiConsole.MarkupLine(
            $"[red]Model '{modelName}' is not supported. Use {string.Join(", ", WhisperModels.SupportedSizes)}.[/]");
        return 2;
    }

    // ── Roster ────────────────────────────────────────────────────
    AgentRosterLoadResult? roster;
    try
    {
        roster = AgentRoster.Load(targetDir);
    }
    catch (RosterException ex)
    {
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
        return 2;
    }

    if (roster is not null)
    {
        // With a roster, each entry owns its directory/mode/subscription.
        if (cliArgs.AgentArguments.Length > 0)
        {
            AnsiConsole.MarkupLine(
                "[red]Arguments after -- cannot be used with an agent roster. Configure backend options for each workspace in New Agent instead.[/]");
            return 2;
        }

        if (cliArgs.DirectoryPath is not null || cliArgs.Notes)
        {
            AnsiConsole.MarkupLine(
                $"[red]--dir and --notes cannot be used with an agent roster ('{Markup.Escape(SanchoPaths.AgentsFile)}'). Configure each agent in the roster file instead.[/]");
            return 2;
        }

        // Roster and model warnings print before the alternate screen.
        foreach (var warning in roster.Warnings)
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(warning)}[/]");
        foreach (var warning in AgentRoster.ModelWarnings(roster.Entries, modelName))
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(warning)}[/]");
    }

    // A roster entry with no explicit backend inherits --agent > config >
    // auto-detect, resolved once for the whole process.
    var needsGlobalBackend = roster is null
        ? !cliArgs.Notes
        : roster.Entries.Any(entry => !entry.Notes && entry.Backend is null) || interactiveRun;
    string? globalBackend = null;
    if (needsGlobalBackend)
    {
        globalBackend = ResolveAgent(cliArgs, stored);
        if (globalBackend is null)
            return 2;
    }

    // One planned entry per endpoint: the implicit agent or a roster entry.
    var planned = new List<PlannedAgent>();
    if (roster is null && !interactiveRun)
    {
        var displayName = AgentRoster.DisplayNameFor(targetDir);
        planned.Add(new PlannedAgent(
            new AgentRosterEntry(
                displayName,
                targetDir,
                cliArgs.Notes ? null : globalBackend,
                cliArgs.Notes,
                false,
                null,
                Thread: null)
            {
                AdditionalArguments = cliArgs.AgentArguments,
            },
            new AgentDescriptor(targetDir, 1, displayName),
            MissingDirectory: false));
    }
    else if (roster is not null)
    {
        for (var index = 0; index < roster.Entries.Count; index++)
        {
            var entry = roster.Entries[index];
            var missingDirectory = !Directory.Exists(entry.Directory);
            planned.Add(new PlannedAgent(
                entry,
                new AgentDescriptor(entry.Name, index + 1, entry.Name),
                MissingDirectory: missingDirectory));

            // A directory missing on restore is an errored row, never an
            // exit-2 validation failure: the other entries must still start.
            if (missingDirectory)
                AnsiConsole.MarkupLine(
                    $"[grey]Agent '{Markup.Escape(entry.Name)}': directory '{Markup.Escape(entry.Directory)}' does not exist — this agent is unavailable.[/]");
        }
    }

    // Thread identity is validated across entries before any session lookup:
    // two entries may share a directory, but not a (backend, thread) pair.
    try
    {
        AgentRoster.ValidateThreads(
            planned.Select(agent => agent.Entry).ToArray(), globalBackend);
    }
    catch (RosterException ex)
    {
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
        return 2;
    }

    var backendNames = planned
        .Where(agent => !agent.Entry.Notes)
        .Select(agent => agent.Entry.Backend ?? globalBackend)
        .Where(backend => backend is not null)
        .Distinct()
        .ToArray();
    if (cliArgs.AgentArguments.Length > 0
        && (backendNames.Contains("dummy") || planned.Count == 0 && globalBackend == "dummy"))
    {
        AnsiConsole.MarkupLine("[red]The dummy assistant does not accept agent arguments.[/]");
        return 2;
    }

    // ffmpeg is the capture backend on Linux/macOS; Windows uses the bundled
    // NAudio package and needs nothing beyond the .NET runtime.
    if (!OperatingSystem.IsWindows())
    {
        try
        {
            FfmpegAudioSource.VerifyFfmpegAvailable();
        }
        catch (InvalidOperationException ex)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
            return 2;
        }
    }

    // Notes entries and dummy need no system prompt; every agent-mode
    // directory owns its .sancho.md.
    foreach (var agent in planned)
    {
        var backend = agent.Entry.Notes ? null : agent.Entry.Backend ?? globalBackend;
        if (agent.MissingDirectory || agent.Entry.Notes || backend is null || backend == "dummy")
            continue;

        try
        {
            var (promptPath, promptCreated) = ClaudeCodeAgentService.EnsureSystemPrompt(agent.Entry.Directory);
            if (promptCreated)
                AnsiConsole.MarkupLine(
                    $"[grey]Created {Path.GetFileName(promptPath)} in {Markup.Escape(agent.Entry.Directory)} with the default system prompt — edit it to customize.[/]");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
            return 2;
        }
    }

    // ── Composition root ──────────────────────────────────────────────
    var services = new ServiceCollection();
    services.AddLogging(builder =>
    {
        builder.ClearProviders();
        // Message-only console output: ANSI styling in messages renders raw,
        // with no level, category, or timestamp prefix.
        builder.AddSerilog(ConsoleLogging.CreateLogger(), dispose: true);
    });
    services.AddSingleton(stored);
    services.AddSingleton(new Display(
        planned.Select(agent => agent.Descriptor).ToArray(),
        showRoster: roster is not null || interactiveRun));
    services.AddSingleton<IAudioStatusSink>(provider =>
        new DisplayAudioStatus(provider.GetRequiredService<Display>()));
    services.AddSingleton<AudioLevelMonitor>();
    services.AddSingleton<AudioSourceFactory>();
    services.AddSingleton<ILocalCommandRunner, ShellCommandRunner>();
    services.AddSingleton<WhisperModelSpec>(whisperSpec); // resolved above: defaults < config < flags
    services.AddSingleton<LocalSttModels>();
    services.AddSingleton<LocalTranscriptionService>();
    services.AddSingleton(cliArgs);

    try
    {
        using var provider = services.BuildServiceProvider();

        var display = provider.GetRequiredService<Display>();
        var loggerFactory = provider.GetRequiredService<ILoggerFactory>();
        var micMonitor = provider.GetRequiredService<AudioLevelMonitor>();
        var commandRunner = provider.GetRequiredService<ILocalCommandRunner>();

        // The one backend-name mapping. P1 keeps mutes shared across agents
        // (per-agent gates are P2). Session identity is the thread: pinned
        // threads claim first, then unpinned entries claim the newest
        // unclaimed session in their directory in roster order.
        var catalog = new AgentCatalog(loggerFactory, new AgentLaunchOptions
        {
            WorkingDirectory = targetDir
        });
        var micMute = new StreamMute();
        var othersMute = new StreamMute();

        // Verification spawns the backend CLI; do it once per distinct name.
        var availability = new Dictionary<string, bool>(StringComparer.Ordinal);
        bool IsAvailable(string backend)
        {
            if (!availability.TryGetValue(backend, out var available))
                availability[backend] = available = catalog.IsAvailable(backend);
            return available;
        }

        var verified = new HashSet<string>(StringComparer.Ordinal);
        void VerifyOnce(string backend)
        {
            if (verified.Add(backend))
                catalog.Verify(backend);
        }

        // Pinned threads claim before any unpinned entry.
        for (var index = 0; index < planned.Count; index++)
        {
            var plannedAgent = planned[index];
            if (plannedAgent.Entry.Notes || plannedAgent.Entry.Thread is null
                || plannedAgent.MissingDirectory)
                continue;

            var plan = AgentStartPlanner.Plan(
                plannedAgent.Entry, globalBackend, roster is not null,
                directoryExists: !plannedAgent.MissingDirectory, IsAvailable);
            if (plan is not AgentStartPlan.Started started)
                continue;

            if (roster is null)
                VerifyOnce(started.Backend);
            var resolved = catalog.ResolveThread(
                started.Backend, plannedAgent.Entry.Directory, plannedAgent.Entry.Thread);
            planned[index] = resolved switch
            {
                ThreadResolution.Resume resume => plannedAgent with { Session = resume.Value },
                ThreadResolution.PinnedMissing => plannedAgent with
                {
                    Session = null,
                    ThreadNote = $"Pinned thread '{plannedAgent.Entry.Thread}' was not found — starting a fresh session.",
                },
                ThreadResolution.PinnedUnavailable => plannedAgent with
                {
                    Session = null,
                    ThreadNote = $"Pinned thread '{plannedAgent.Entry.Thread}' is unavailable for resume — starting a fresh session.",
                },
                ThreadResolution.Fresh => plannedAgent with { Session = null },
                _ => throw new UnreachableException("Unhandled thread resolution."),
            };
        }

        // Unpinned entries claim the newest unclaimed session, in roster order.
        for (var index = 0; index < planned.Count; index++)
        {
            var plannedAgent = planned[index];
            if (plannedAgent.Entry.Notes || plannedAgent.Entry.Thread is not null
                || plannedAgent.MissingDirectory)
                continue;

            var plan = AgentStartPlanner.Plan(
                plannedAgent.Entry, globalBackend, roster is not null,
                directoryExists: !plannedAgent.MissingDirectory, IsAvailable);
            if (plan is not AgentStartPlan.Started started)
                continue;

            if (roster is null)
                VerifyOnce(started.Backend);
            var resolved = catalog.ResolveThread(
                started.Backend, plannedAgent.Entry.Directory, pinned: null);
            planned[index] = resolved switch
            {
                ThreadResolution.Resume resume => plannedAgent with { Session = resume.Value },
                ThreadResolution.Fresh => plannedAgent with { Session = null },
                ThreadResolution.PinnedMissing or ThreadResolution.PinnedUnavailable
                    => throw new UnreachableException("Unpinned resolution returned a pinned result."),
                _ => throw new UnreachableException("Unhandled thread resolution."),
            };
        }

        // The planner owns the start/notes/errored-row decision; this only
        // constructs the service once the decision is Start. No roster keeps
        // today's exit-2 on an unavailable explicit backend.
        (AgentService? Agent, string? Failure) CreateAgentFor(
            AgentRosterEntry entry, string backend, string? session)
        {
            try
            {
                if (roster is null)
                    VerifyOnce(backend);
                return (catalog.Create(
                    backend,
                    entry.Directory,
                    session,
                    entry.PermissionMode,
                    entry.AdditionalArguments), null);
            }
            catch (InvalidOperationException ex) when (roster is not null)
            {
                return (null, $"Assistant unavailable — {ex.Message}");
            }
        }

        var workspaces = new List<AgentWorkspace>();
        foreach (var plannedAgent in planned)
        {
            var entry = plannedAgent.Entry;
            var plan = AgentStartPlanner.Plan(
                entry,
                globalBackend,
                roster is not null,
                directoryExists: !plannedAgent.MissingDirectory,
                IsAvailable);
            AgentService? agent = null;
            string? failure;
            switch (plan)
            {
                case AgentStartPlan.Started started:
                    (agent, failure) = CreateAgentFor(
                        entry, started.Backend, plannedAgent.Session);
                    break;
                case AgentStartPlan.Notes:
                    failure = null;
                    break;
                case AgentStartPlan.NotStarted notStarted:
                    failure = notStarted.Failure;
                    break;
                default:
                    throw new UnreachableException(
                        $"Unhandled agent start plan: {plan.GetType().Name}");
            }

            var workspace = new AgentWorkspace(
                plannedAgent.Descriptor,
                agent,
                entry.Directory,
                entry.Notes,
                subscribesToOthers: entry.Others,
                plannedAgent.Session,
                micMute,
                othersMute,
                display,
                micMonitor,
                commandRunner,
                loggerFactory.CreateLogger<AgentWorkspace>(),
                loggerFactory.CreateLogger<LocalLane>());
            workspace.InitializeDisplay();
            if (plannedAgent.ThreadNote is { } note)
            {
                AnsiConsole.MarkupLine(
                    $"[yellow]Agent '{Markup.Escape(entry.Name)}': {Markup.Escape(note)}[/]");
                workspace.AppendLine($"⚠ {note}", Display.HistoryColor.Warn);
            }
            if (failure is not null)
                workspace.Fail(failure);
            workspaces.Add(workspace);
        }

        var runtimeEntries = planned.Select(agent => agent.Entry).ToList();
        (AgentWorkspace Workspace, AgentRosterEntry Entry) CreateRuntimeWorkspace(
            int number, AgentCreationChoice choice)
        {
            var directory = choice.Directory;
            var backend = choice switch
            {
                AgentCreationChoice.BackendChoice selected => selected.Backend,
                AgentCreationChoice.NotesChoice => null,
                _ => throw new UnreachableException($"Unknown agent creation choice: {choice.GetType().Name}."),
            };
            var permissionMode = choice is AgentCreationChoice.BackendChoice backendChoice
                ? backendChoice.PermissionMode
                : null;
            var additionalArguments = choice is AgentCreationChoice.BackendChoice configuredChoice
                ? configuredChoice.AdditionalArguments.ToArray()
                : Array.Empty<string>();
            if (roster is null && runtimeEntries.Count == 0)
                additionalArguments = [.. cliArgs.AgentArguments, .. additionalArguments];
            var meetingMode = choice switch
            {
                AgentCreationChoice.BackendChoice selected => selected.MeetingMode,
                AgentCreationChoice.NotesChoice => false,
                _ => throw new UnreachableException($"Unknown agent creation choice: {choice.GetType().Name}."),
            };
            var leaf = AgentRoster.DisplayNameFor(directory);
            var names = runtimeEntries.Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var name = leaf;
            for (var suffix = 2; names.Contains(name); suffix++)
                name = $"{leaf}#{suffix}";

            string? thread = null;
            AgentService? agent = null;
            if (backend is not null)
            {
                VerifyOnce(backend);
                if (backend != "dummy")
                    ClaudeCodeAgentService.EnsureSystemPrompt(directory);
                // A runtime-created agent always starts a fresh session. The
                // catalog only auto-claims existing sessions during startup;
                // resolving here could accidentally claim another live agent's
                // newly-created session before its id is in the startup claim set.
                agent = catalog.Create(
                    backend,
                    directory,
                    sessionId: null,
                    permissionMode,
                    additionalArguments);
            }
            var entry = new AgentRosterEntry(
                name,
                directory,
                backend,
                cliArgs.Notes,
                meetingMode,
                null,
                thread)
            {
                PermissionMode = permissionMode,
                AdditionalArguments = additionalArguments,
            };

            var descriptor = new AgentDescriptor(name, number, name);
            var workspace = new AgentWorkspace(
                descriptor,
                agent,
                directory,
                entry.Notes,
                entry.Others,
                thread,
                new StreamMute(),
                new StreamMute(),
                display,
                micMonitor,
                commandRunner,
                loggerFactory.CreateLogger<AgentWorkspace>(),
                loggerFactory.CreateLogger<LocalLane>());
            return (workspace, entry);
        }

        AgentWorkspace CreateCodexChildWorkspace(
            AgentWorkspace parent, AgentService.SessionSummary childSession)
        {
            AgentRosterEntry parentEntry;
            lock (runtimeEntries)
            {
                parentEntry = runtimeEntries.FirstOrDefault(entry => entry.Name == parent.Id)
                    ?? throw new InvalidOperationException(
                        $"Could not find the persisted settings for parent agent '{parent.Id}'.");
            }
            var childName = string.IsNullOrWhiteSpace(childSession.SubagentName)
                ? childSession.Id[..Math.Min(childSession.Id.Length, 8)]
                : childSession.SubagentName;
            var childId = $"{parent.Id}::subagent::{childSession.Id}";
            var descriptor = new AgentDescriptor(
                childId,
                parent.Descriptor.Number,
                childName,
                parent.Id);
            var agent = catalog.Create(
                "codex",
                parent.Directory,
                childSession.Id,
                parentEntry.PermissionMode,
                parentEntry.AdditionalArguments);
            return new AgentWorkspace(
                descriptor,
                agent,
                parent.Directory,
                notesMode: false,
                subscribesToOthers: false,
                childSession.Id,
                new StreamMute(),
                new StreamMute(),
                display,
                micMonitor,
                commandRunner,
                loggerFactory.CreateLogger<AgentWorkspace>(),
                loggerFactory.CreateLogger<LocalLane>());
        }

        void PersistRuntimeRoster(IReadOnlyList<AgentRosterEntry> entries)
        {
            AgentRoster.Save(entries);
            lock (runtimeEntries)
            {
                runtimeEntries.Clear();
                runtimeEntries.AddRange(entries);
            }
        }

        using var cts = new CancellationTokenSource();

        // ── Model download ─────────────────────────────────────────────
        // The selected whisper size was resolved above; download it now, at
        // the very start, so the run never stalls mid-transcription waiting
        // for model files. (The transcription service re-checks later, but
        // that is a fast path once the files are on disk.)
        try
        {
            var models = provider.GetRequiredService<LocalSttModels>();
            if (await models.EnsureDownloadedAsync(cts.Token) is null)
            {
                AnsiConsole.MarkupLine(
                    "[red]Could not download the speech model — check your connection and restart Sancho.[/]");
                return 2;
            }
        }
        catch (OperationCanceledException)
        {
            return 0; // cancelled before the run began (Ctrl+C)
        }

        var orchestrator = new Orchestrator(
            provider.GetRequiredService<AudioSourceFactory>(),
            provider.GetRequiredService<LocalTranscriptionService>(),
            cliArgs,
            workspaces,
            display,
            micMonitor,
            provider.GetRequiredService<ILogger<Orchestrator>>(),
            runtimeEntries,
            persistRoster: PersistRuntimeRoster,
            installedBackends: cliArgs.Notes
                ? []
                : AgentDetector.InstalledBackends(),
            defaultBackend: globalBackend,
            launchDirectory: targetDir,
            createConfiguredWorkspace: CreateRuntimeWorkspace,
            createCodexChildWorkspace: CreateCodexChildWorkspace);

        await orchestrator.RunAsync(cts.Token);

        return 0;
    }
    catch (InvalidOperationException ex)
    {
        // e.g. the agent factory's VerifyAvailable failed.
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
        return 2;
    }
}

return await Run();

/// <summary>One planned endpoint: validated roster data, display identity and restore state.</summary>
internal sealed record PlannedAgent(
    AgentRosterEntry Entry,
    AgentDescriptor Descriptor,
    bool MissingDirectory,
    string? Session = null,
    string? ThreadNote = null);

/// <summary>Console logging in Sancho's raw display style.</summary>
internal static class ConsoleLogging
{
    /// <summary>
    /// Message-only console sink (no level, category, or timestamp prefix), so
    /// ANSI escape codes in messages render as colour rather than literal text.
    /// </summary>
    internal static Serilog.Core.Logger CreateLogger() =>
        new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Console(outputTemplate: "{Message:lj}{NewLine}{Exception}")
            .CreateLogger();
}
