using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Config;
using Sancho.Console.LocalCommands;
using Sancho.Console.Orchestration;
using Sancho.Console.Transcription;
using Serilog;
using Serilog.Core;
using Spectre.Console;


try
{
    Console.OutputEncoding = Encoding.UTF8;
}
catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
{
}


Environment.SetEnvironmentVariable("SHERPA_ONNX_LOG_LEVEL", "WARNING");


static string? ResolveAgent(SanchoConfig stored)
{
    var explicitName = stored.Agent?.ToLowerInvariant();
    if (explicitName is not null)
    {
        if (!AgentCatalog.IsKnownBackend(explicitName))
        {
            AnsiConsole.MarkupLine(
                $"[red]Agent '{explicitName}' is not supported yet. Use 'claude', 'cursor', 'hermes', 'codex' or 'dummy'.[/]");
            return null;
        }

        return explicitName;
    }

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


async Task<int> Run()
{
    TerminalSupport.EnsureAnsiSupport();

    var targetDir = Path.TrimEndingDirectorySeparator(Directory.GetCurrentDirectory());

    var stored = ConfigStore.Load();
    var interactiveRun = !Console.IsInputRedirected;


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
        foreach (var warning in roster.Warnings)
            AnsiConsole.MarkupLine($"[grey]{Markup.Escape(warning)}[/]");
    }


    var needsGlobalBackend = roster is null || roster.Entries.Any(entry => entry.Backend is null) || interactiveRun;
    string? globalBackend = null;
    if (needsGlobalBackend)
    {
        globalBackend = ResolveAgent(stored);
        if (globalBackend is null)
            return 2;
    }


    var planned = new List<PlannedAgent>();
    if (roster is null && !interactiveRun)
    {
        var displayName = AgentRoster.DisplayNameFor(targetDir);
        planned.Add(new PlannedAgent(
            new AgentRosterEntry(
                displayName,
                targetDir,
                globalBackend,
                false,
                Thread: null),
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


            if (missingDirectory)
                AnsiConsole.MarkupLine(
                    $"[grey]Agent '{Markup.Escape(entry.Name)}': directory '{Markup.Escape(entry.Directory)}' does not exist — this agent is unavailable.[/]");
        }
    }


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


    foreach (var agent in planned)
    {
        var backend = agent.Entry.Backend ?? globalBackend;
        if (agent.MissingDirectory || backend is null || backend == "dummy")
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


    var services = new ServiceCollection();
    services.AddLogging(builder =>
    {
        builder.ClearProviders();


        builder.AddSerilog(ConsoleLogging.CreateLogger(), dispose: true);
    });
    services.AddSingleton(stored);
    services.AddSingleton(new Display(
        planned.Select(agent => agent.Descriptor).ToArray(),
        showRoster: roster is not null || interactiveRun));
    services.AddSingleton<IAudioStatusSink>(provider =>
        new DisplayAudioStatus(provider.GetRequiredService<Display>()));
    services.AddSingleton<AudioLevelMonitor>();
    services.AddSingleton(sp => new AudioSourceFactory(
        sp.GetRequiredService<ILoggerFactory>(), sp.GetRequiredService<IAudioStatusSink>()));
    services.AddSingleton<ILocalCommandRunner, ShellCommandRunner>();
    services.AddSingleton<LocalSttModels>();
    services.AddSingleton<LocalTranscriptionService>();

    try
    {
        await using var provider = services.BuildServiceProvider();

        var display = provider.GetRequiredService<Display>();
        var loggerFactory = provider.GetRequiredService<ILoggerFactory>();
        var micMonitor = provider.GetRequiredService<AudioLevelMonitor>();
        var commandRunner = provider.GetRequiredService<ILocalCommandRunner>();


        var catalog = new AgentCatalog(loggerFactory, new AgentLaunchOptions
        {
            WorkingDirectory = targetDir
        });
        var micMute = new StreamMute();
        var othersMute = new StreamMute();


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
                AgentCatalog.Verify(backend);
        }


        for (var index = 0; index < planned.Count; index++)
        {
            var plannedAgent = planned[index];
            if (plannedAgent.Entry.Thread is null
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
                    ThreadNote =
                    $"Pinned thread '{plannedAgent.Entry.Thread}' was not found — starting a fresh session."
                },
                ThreadResolution.PinnedUnavailable => plannedAgent with
                {
                    Session = null,
                    ThreadNote =
                    $"Pinned thread '{plannedAgent.Entry.Thread}' is unavailable for resume — starting a fresh session."
                },
                ThreadResolution.Fresh => plannedAgent with { Session = null },
                _ => throw new UnreachableException("Unhandled thread resolution.")
            };
        }


        for (var index = 0; index < planned.Count; index++)
        {
            var plannedAgent = planned[index];
            if (plannedAgent.Entry.Thread is not null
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
                _ => throw new UnreachableException("Unhandled thread resolution.")
            };
        }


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
                subscribesToOthers: entry.Others,
                plannedAgent.Session,
                micMute,
                othersMute,
                display,
                micMonitor,
                commandRunner,
                loggerFactory);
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
                _ => throw new UnreachableException($"Unknown agent creation choice: {choice.GetType().Name}.")
            };
            var backendChoice = (AgentCreationChoice.BackendChoice)choice;
            var permissionMode = backendChoice.PermissionMode;
            var additionalArguments = backendChoice.AdditionalArguments.ToArray();
            var meetingMode = backendChoice.MeetingMode;
            var leaf = AgentRoster.DisplayNameFor(directory);
            var names = runtimeEntries.Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var name = leaf;
            for (var suffix = 2; names.Contains(name); suffix++)
                name = $"{leaf}#{suffix}";

            string? thread = null;
            VerifyOnce(backend);
            if (backend != "dummy")
                ClaudeCodeAgentService.EnsureSystemPrompt(directory);


            var agent = catalog.Create(
                backend,
                directory,
                sessionId: null,
                permissionMode,
                additionalArguments);
            var entry = new AgentRosterEntry(
                name,
                directory,
                backend,
                meetingMode,
                thread)
            {
                PermissionMode = permissionMode,
                AdditionalArguments = additionalArguments
            };

            var descriptor = new AgentDescriptor(name, number, name);
            var workspace = new AgentWorkspace(
                descriptor,
                agent,
                directory,
                entry.Others,
                thread,
                new StreamMute(),
                new StreamMute(),
                display,
                micMonitor,
                commandRunner,
                loggerFactory);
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
                subscribesToOthers: false,
                childSession.Id,
                new StreamMute(),
                new StreamMute(),
                display,
                micMonitor,
                commandRunner,
                loggerFactory);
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
            return 0;
        }

        var orchestrator = new Orchestrator(
            provider.GetRequiredService<AudioSourceFactory>(),
            provider.GetRequiredService<LocalTranscriptionService>(),
            workspaces,
            display,
            micMonitor,
            provider.GetRequiredService<ILogger<Orchestrator>>(),
            runtimeEntries,
            persistRoster: PersistRuntimeRoster,
            installedBackends: AgentDetector.InstalledBackends(),
            defaultBackend: globalBackend,
            launchDirectory: targetDir,
            createConfiguredWorkspace: CreateRuntimeWorkspace,
            createCodexChildWorkspace: CreateCodexChildWorkspace);

        await orchestrator.RunAsync(cts.Token);

        return 0;
    }
    catch (InvalidOperationException ex)
    {
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
        return 2;
    }
}

return await Run();


internal sealed record PlannedAgent(
    AgentRosterEntry Entry,
    AgentDescriptor Descriptor,
    bool MissingDirectory,
    string? Session = null,
    string? ThreadNote = null);


internal static class ConsoleLogging
{
    internal static Logger CreateLogger() =>
        new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Console(outputTemplate: "{Message:lj}{NewLine}{Exception}")
            .CreateLogger();
}