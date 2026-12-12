using System.Diagnostics;
using Sancho.Console.Cli;
using Xunit;

namespace Sancho.Tests;

public class CliSurfaceTests
{
    private static async Task<(int ExitCode, string Output)> Run(string configDirectory, params string[] arguments)
    {
        var info = new ProcessStartInfo("dotnet")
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
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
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

    [Fact]
    public void RootOptionsAreHelpModelMicrophoneSelectionAndVersion()
    {
        var names = CliSchema.CreateCommand().Options
            .Select(option => option.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(["--help", "--model", "--select-microphone", "--version"], names);
    }

    [Theory]
    [InlineData("--help", "--help")]
    [InlineData("--version", "0.1.0")]
    public async Task HelpAndVersionExitBeforeCreatingConfiguration(string option, string expectedText)
    {
        var directory = Path.Combine(Path.GetTempPath(), "sancho-cli-" + Guid.NewGuid());
        try
        {
            var result = await Run(directory, option);
            Assert.Equal(0, result.ExitCode);
            Assert.Contains(expectedText, result.Output, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(directory));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }

    [Theory]
    [InlineData("config", "get")]
    public async Task RemovedFlagsAndConfigCommandsExitWithUsageError(params string[] arguments)
    {
        var directory = Path.Combine(Path.GetTempPath(), "sancho-cli-removed-" + Guid.NewGuid());
        try
        {
            var result = await Run(directory, arguments);

            Assert.Equal(2, result.ExitCode);
            Assert.False(Directory.Exists(directory));
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, true);
        }
    }
}
