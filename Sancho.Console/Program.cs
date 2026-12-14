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
using Sancho.Console.UI;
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
            AnsiConsole.MarkupLine(
                $"[grey]Saved 'agent: {chosen.Name}' — change it with 'sancho config set agent <name>'.[/]");
            return chosen.Name;
        }
    }
}


async Task<int> Run()
{
    Terminal.EnsureAnsiSupport();

    var agents = await AgentConfigStore.LoadAsync();
    // TODO: Move to agent builders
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

    var services = new ServiceCollection();
    services.AddLogging(builder =>
    {
        builder.ClearProviders();
        builder.AddSerilog(ConsoleLogging.CreateLogger(), dispose: true);
    });

    services.AddSingleton(new Display());
    services.AddSingleton<AudioLevelMonitor>();
    services.AddSingleton(sp => new AudioSourceFactory(sp.GetRequiredService<ILoggerFactory>()));
    services.AddSingleton<ILocalCommandRunner, ShellCommandRunner>();
    services.AddSingleton(WhisperModels.Medium);
    services.AddSingleton<LocalSttModels>();
    services.AddSingleton<LocalTranscriptionService>();
    services.AddSingleton<AgentBuilderFactory>();

    try
    {
        await using var provider = services.BuildServiceProvider();

        var display = provider.GetRequiredService<Display>();
        var loggerFactory = provider.GetRequiredService<ILoggerFactory>();
        var micMonitor = provider.GetRequiredService<AudioLevelMonitor>();
        var commandRunner = provider.GetRequiredService<ILocalCommandRunner>();


        var factory = new AgentBuilderFactory([], loggerFactory);
        var workspaces = new List<AgentWorkspace>();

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
            var entry = new AgentConfig("New Agent", backend, directory, null!, permissionMode);

            ClaudeCodeAgentService.EnsureSystemPrompt(directory);

            var agent = factory.Build(entry);

            var descriptor = new AgentDescriptor("name", number, "987AB16E-DB8C-4E41-A02B-7C5FF13944B0");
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
            persistRoster: PersistRuntimeRoster,
            agentBuilderFactory: factory,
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


namespace Sancho.Console
{
    internal static class ConsoleLogging
    {
        internal static Logger CreateLogger() =>
            new LoggerConfiguration()
                .MinimumLevel.Information()
                .WriteTo.Console(outputTemplate: "{Message:lj}{NewLine}{Exception}")
                .CreateLogger();
    }
}