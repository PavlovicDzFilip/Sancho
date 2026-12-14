using System.Diagnostics;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Audio.Unix;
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
        if (!AgentDetector.IsSupported(explicitName))
        {
            AnsiConsole.MarkupLine(
                $"[red]Agent '{explicitName}' is not supported yet. Use 'claude', 'cursor', 'hermes', 'codex' or 'dummy'.[/]");
            return null;
        }

        return explicitName;
    }

    var available = AgentDetector.Supported
        .Where(agent => AgentDetector.IsBackendOnPath(agent.Name))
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


    IReadOnlyList<AgentConfig>? roster;
    try
    {
        roster = AgentConfigStore.Load(targetDir, defaultBackend: stored.Agent);
    }
    catch (AgentConfigException ex)
    {
        AnsiConsole.MarkupLine($"[red]{Markup.Escape(ex.Message)}[/]");
        return 2;
    }

    var needsGlobalBackend = roster is null
                             || roster.Any(entry => string.IsNullOrWhiteSpace(entry.Backend));
    string? globalBackend = roster?.FirstOrDefault()?.Backend ?? stored.Agent;
    if (needsGlobalBackend)
    {
        globalBackend = ResolveAgent(stored);
        if (globalBackend is null)
            return 2;
    }

    if (roster is not null && globalBackend is not null)
        roster = roster.Select(entry => string.IsNullOrWhiteSpace(entry.Backend)
                ? entry with { Backend = globalBackend }
                : entry)
            .ToArray();


    var planned = new List<PlannedAgent>();
    if (roster is null && !interactiveRun)
    {
        var displayName = AgentConfigStore.NameFor(targetDir);
        planned.Add(new PlannedAgent(
            new AgentConfig(
                displayName,
                globalBackend!,
                targetDir)
            {
                Others = false
            },
            new AgentDescriptor(targetDir, 1, displayName),
            MissingDirectory: false));
    }
    else if (roster is not null)
    {
        for (var index = 0; index < roster.Count; index++)
        {
            var entry = roster[index];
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
        var backend = agent.Entry.Backend;
        if (agent.MissingDirectory || backend is null || backend == "dummy")
            continue;

        if (!AgentDetector.IsBackendOnPath(backend))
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
    services.AddSingleton<AudioLevelMonitor>();
    services.AddSingleton(sp => new AudioSourceFactory(sp.GetRequiredService<ILoggerFactory>()));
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


        var factory = new AgentBuilderFactory(planned.Select(agent => agent.Entry), loggerFactory);
        var micMute = new StreamMute();
        var othersMute = new StreamMute();
        var workspaces = new List<AgentWorkspace>();
        foreach (var plannedAgent in planned)
        {
            var entry = plannedAgent.Entry;
            var agent = factory.Build(entry);
            var workspace = new AgentWorkspace(
                plannedAgent.Descriptor,
                agent,
                entry.Directory,
                subscribesToOthers: entry.Others,
                micMute,
                othersMute,
                display,
                micMonitor,
                commandRunner,
                loggerFactory);
            workspace.InitializeDisplay();
            if (plannedAgent.MissingDirectory)
                workspace.Fail($"Directory '{entry.Directory}' does not exist.");
            workspaces.Add(workspace);
        }

        var runtimeEntries = planned.Select(agent => agent.Entry).ToList();

        (AgentWorkspace Workspace, AgentConfig Entry) CreateRuntimeWorkspace(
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
            var leaf = AgentConfigStore.NameFor(directory);
            var names = runtimeEntries.Select(entry => entry.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var name = leaf;
            for (var suffix = 2; names.Contains(name); suffix++)
                name = $"{leaf}#{suffix}";

            var entry = new AgentConfig(name, backend, directory)
            {
                SessionId = null,
                Permission = permissionMode,
                AdditionalArguments = additionalArguments,
                Others = meetingMode
            };
            if (backend != "dummy")
                ClaudeCodeAgentService.EnsureSystemPrompt(directory);

            var agent = factory.Build(entry);

            var descriptor = new AgentDescriptor(name, number, name);
            var workspace = new AgentWorkspace(
                descriptor,
                agent,
                directory,
                entry.Others,
                new StreamMute(),
                new StreamMute(),
                display,
                micMonitor,
                commandRunner,
                loggerFactory);
            return (workspace, entry);
        }

        void PersistRuntimeRoster(IReadOnlyList<AgentConfig> entries)
        {
            AgentConfigStore.Save(entries);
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
            agentBuilders: factory.Builders,
            defaultBackend: globalBackend,
            launchDirectory: targetDir,
            createConfiguredWorkspace: CreateRuntimeWorkspace);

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
    AgentConfig Entry,
    AgentDescriptor Descriptor,
    bool MissingDirectory);


internal static class ConsoleLogging
{
    internal static Logger CreateLogger() =>
        new LoggerConfiguration()
            .MinimumLevel.Information()
            .WriteTo.Console(outputTemplate: "{Message:lj}{NewLine}{Exception}")
            .CreateLogger();
}