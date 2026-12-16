using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sancho;
using Sancho.Agents;
using Sancho.Providers;
using Sancho.Storage;
using Sancho.UI;
using Serilog;
using Terminal.Gui.App;

using var instance = SingleInstanceLock.TryAcquire("Sancho");
if (instance is null)
{
    Console.Error.WriteLine("Sancho is already running.");
    return 1;
}

var home = SanchoHome.ForCurrentUser();

using var services = new ServiceCollection()
    .AddSingleton(home)
    .AddLogging(logging => logging.AddSerilog(
        new LoggerConfiguration()
            .WriteTo.File(
                home.LogFile,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {SourceContext}: {Message:lj}{NewLine}{Exception}",
                fileSizeLimitBytes: 5 * 1024 * 1024,
                rollOnFileSizeLimit: true,
                retainedFileCountLimit: 2)
            .CreateLogger(),
        dispose: true))
    .AddSingleton(TimeProvider.System)
    .AddSingleton(_ => Application.Create())
    .AddSingleton<IProvider, ClaudeCodeProvider>()
    .AddSingleton<IProvider, CodexProvider>()
    .AddSingleton<IProvider, CursorAgentProvider>()
    .AddSingleton<AgentStore>()
    .AddSingleton<AgentList>()
    .AddSingleton<MainWindow>()
    .BuildServiceProvider();

var logger = services.GetRequiredService<ILogger<Program>>();
logger.LogInformation("Sancho started");

var agents = services.GetRequiredService<AgentList>();
try
{
    agents.Load();
}
catch (Exception exception) when (exception is JsonException or InvalidDataException or IOException or UnauthorizedAccessException)
{
    logger.LogCritical(exception, "Could not load {AgentsFile}", home.AgentsFile);
    Console.Error.WriteLine($"Could not load {home.AgentsFile}: {exception.Message}");
    return 1;
}

try
{
    var app = services.GetRequiredService<IApplication>();
    app.Init();
    app.Run(services.GetRequiredService<MainWindow>());
    agents.Save();
}
catch (Exception exception)
{
    logger.LogCritical(exception, "Sancho stopped after an unexpected error");
    throw;
}

logger.LogInformation("Sancho stopped");
return 0;
