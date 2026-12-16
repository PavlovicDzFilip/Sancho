using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sancho;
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
    .AddSingleton<MainWindow>()
    .BuildServiceProvider();

var logger = services.GetRequiredService<ILogger<Program>>();
logger.LogInformation("Sancho started");

try
{
    var app = services.GetRequiredService<IApplication>();
    app.Init();
    app.Run(services.GetRequiredService<MainWindow>());
}
catch (Exception exception)
{
    logger.LogCritical(exception, "Sancho stopped after an unexpected error");
    throw;
}

logger.LogInformation("Sancho stopped");
return 0;
