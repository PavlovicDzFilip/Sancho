using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Providers;

namespace Sancho.Tests;

public class ProviderProcessTests
{
    // Sets the script's console input and output to UTF-8 without a byte order mark, matching the streams ProviderProcess uses.
    private const string EncodingSetup =
        "[Console]::InputEncoding = [System.Text.UTF8Encoding]::new($false); [Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false); ";

    [Fact]
    public async Task WriteLineAsync_LineReachesTheProcessAndItsAnswerComesBack()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var process = ProviderProcess.Start(
            PowerShellPath(),
            PowerShellArguments("$line = [Console]::In.ReadLine(); [Console]::Out.WriteLine('got ' + $line); [Console]::Error.WriteLine('last error')"),
            temporary.Path,
            NullLogger.Instance);

        await process.WriteLineAsync("{\"text\":\"café\"}");

        Assert.Equal("got {\"text\":\"café\"}", await process.Lines.ReadAsync(cancellation.Token));
        await process.Lines.Completion.WaitAsync(TimeSpan.FromSeconds(30), cancellation.Token);
        Assert.Equal("last error", process.LastErrorLine);
    }

    [Fact]
    public async Task CloseInput_ProcessReadingToTheEnd_GetsEverythingWritten()
    {
        using var temporary = new TemporaryDirectory();
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        using var process = ProviderProcess.Start(
            PowerShellPath(),
            PowerShellArguments("$all = [Console]::In.ReadToEnd(); [Console]::Out.WriteLine('got ' + $all.Replace([string][char]10, '|'))"),
            temporary.Path,
            NullLogger.Instance);

        await process.WriteLineAsync("first");
        await process.WriteLineAsync("second");
        process.CloseInput();

        Assert.Equal("got first|second|", await process.Lines.ReadAsync(cancellation.Token));
    }

    [Fact]
    public async Task Dispose_RunningProcess_KillsItAndEndsItsLines()
    {
        using var temporary = new TemporaryDirectory();
        using var process = ProviderProcess.Start(PowerShellPath(), PowerShellArguments("Start-Sleep -Seconds 60"), temporary.Path, NullLogger.Instance);

        process.Dispose();

        await process.Lines.Completion.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        Assert.True(process.HasExited);
    }

    private static string PowerShellPath() => PathSearch.Find("pwsh") ?? "powershell.exe";

    private static string[] PowerShellArguments(string script) => ["-NoProfile", "-NonInteractive", "-Command", EncodingSetup + script];
}
