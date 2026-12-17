using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Sancho;
using Sancho.Agents;
using Sancho.Audio;
using Sancho.Providers;
using Sancho.Shell;
using Sancho.Speech;
using Sancho.Storage;
using Sancho.UI;
using Serilog;
using Terminal.Gui.App;

// The audio captures use WASAPI, so the check comes before they are registered: the analyzer then accepts those registrations.
if (!OperatingSystem.IsWindows())
{
    Console.Error.WriteLine("Sancho runs only on Windows.");
    return 1;
}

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
    .AddSingleton<ShellCommandRunner>()
    .AddSingleton<IMainThread, ApplicationMainThread>()
    .AddSingleton<AgentList>()
    .AddSingleton(_ => new HttpClient { Timeout = TimeSpan.FromMinutes(30) })
    .AddSingleton<SpeechModels>()
    .AddSingleton<Transcriber>()
    .AddSingleton<IAudioCapture, MicrophoneCapture>()
    .AddSingleton<IAudioCapture, LoopbackCapture>()
    .AddSingleton<AudioInputs>()
    .AddSingleton<MainWindow>()
    .BuildServiceProvider();

var logger = services.GetRequiredService<ILogger<Program>>();
logger.LogInformation("Sancho started");

try
{
    new Instructions(home).WriteDefaultIfMissing();
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
{
    logger.LogWarning(exception, "Could not write the default Instructions to {InstructionsFile}", home.InstructionsFile);
}

var models = services.GetRequiredService<SpeechModels>();
try
{
    models.MoveOldModels();
}
catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
{
    logger.LogWarning(exception, "Could not rename the old speech models folder to {SpeechModelsDirectory}", home.SpeechModelsDirectory);
}

var audio = services.GetRequiredService<AudioInputs>();
try
{
    audio.Load();
}
catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
{
    logger.LogCritical(exception, "Could not load {ConfigFile}", home.ConfigFile);
    Console.Error.WriteLine($"Could not load {home.ConfigFile}: {exception.Message}");
    return 1;
}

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

var transcriber = services.GetRequiredService<Transcriber>();
audio.FrameCaptured += transcriber.Accept;
audio.CaptureStopped += transcriber.OnCaptureStopped;
transcriber.SpeechStarted += (input, _) => agents.OnSpeechStarted(input);
transcriber.SpeechEnded += (input, at) => agents.OnSpeechEnded(input, at);
transcriber.Transcribed += agents.Route;

var quitDone = new TaskCompletionSource();
try
{
    var app = services.GetRequiredService<IApplication>();
    app.Init();
    var window = services.GetRequiredService<MainWindow>();
    var time = services.GetRequiredService<TimeProvider>();
    var model = SpeechModels.Choose(audio.Config.SpeechModel);
    var loading = new CancellationTokenSource();
    _ = Task.Run(() => transcriber.LoadAsync(models, model, files => new SherpaSpeechRecognizer(files, time.TimestampFrequency), loading.Token));
    // Closing the terminal raises SIGHUP, on Windows too, and SIGTERM asks Sancho to stop. Both quit like a double Ctrl+C, so Shell commands
    // are stopped and recorded: they have hidden consoles of their own, so the close never reaches them.
    using var terminalClosed = PosixSignalRegistration.Create(PosixSignal.SIGHUP, QuitOnSignal);
    using var stopAsked = PosixSignalRegistration.Create(PosixSignal.SIGTERM, QuitOnSignal);
    app.Run(window);
    loading.Cancel();
    transcriber.Dispose();
    audio.Dispose();
    agents.CloseAll();
    agents.Save();
    logger.LogInformation("Sancho stopped");
    // Lets a waiting signal handler return, which can end the process at once, so it comes last. It must come before the
    // registrations are disposed at the end of this block: on Windows, disposing one waits for its running handler.
    quitDone.TrySetResult();

    void QuitOnSignal(PosixSignalContext context)
    {
        logger.LogInformation("Quitting after {Signal}", context.Signal.ToString());
        try
        {
            app.Invoke(window.QuitAtOnce);
        }
        catch (NotInitializedException)
        {
            // The main loop has already ended, so Sancho is quitting anyway.
        }

        // The handler runs on a thread of its own. Windows ends the process about 5 seconds after its console closes, so the main
        // thread gets 4 seconds to quit. Returning ends the process the way the signal normally does.
        quitDone.Task.Wait(TimeSpan.FromSeconds(4));
    }
}
catch (Exception exception)
{
    logger.LogCritical(exception, "Sancho stopped after an unexpected error");
    throw;
}

return 0;
