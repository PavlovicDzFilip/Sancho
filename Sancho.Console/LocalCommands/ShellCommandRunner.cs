using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Sancho.Console.LocalCommands;

internal sealed class ShellCommandRunner(ILogger<ShellCommandRunner> logger) : ILocalCommandRunner
{
    internal const int MaxLineChars = 64 * 1024;

    private const int ReadChunkChars = 4096;
    private const int OutputBufferLines = 256;

    public async Task<LocalCommandResult> RunAsync(
        string command,
        string workingDirectory,
        Action<string> onOutputLine,
        CancellationToken ct)
    {
        Process process;
        try
        {
            process = Process.Start(BuildStartInfo(command, workingDirectory, OperatingSystem.IsWindows()))
                      ?? throw new InvalidOperationException("The shell process did not start.");
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
        {
            logger.LogWarning(ex, "Could not start a local command");
            return new LocalCommandResult.FailedToStart(ex.Message);
        }

        using (process)
        {
            CloseStandardInput(process);

            var output = Channel.CreateBounded<string>(new BoundedChannelOptions(OutputBufferLines)
            {
                SingleReader = true,
                SingleWriter = false
            });
            var stdout = PumpAsync(process.StandardOutput, output.Writer, ct);
            var stderr = PumpAsync(process.StandardError, output.Writer, ct);
            _ = Task.WhenAll(stdout, stderr).ContinueWith(
                _ => output.Writer.TryComplete(), TaskScheduler.Default);

            try
            {
                await using var cancelRegistration = ct.Register(() => KillProcessTree(process));
                await foreach (var line in output.Reader.ReadAllAsync(ct))
                    onOutputLine(line);

                await process.WaitForExitAsync(ct);
                await Task.WhenAll(stdout, stderr);
                return new LocalCommandResult.Completed(process.ExitCode);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new LocalCommandResult.Cancelled();
            }
            catch (Exception ex) when (ex is IOException or ObjectDisposedException)
            {
                logger.LogDebug(ex, "Local command output stream closed");


                if (process.HasExited)
                    return new LocalCommandResult.Completed(process.ExitCode);
                throw;
            }
            finally
            {
                KillProcessTree(process);
            }
        }
    }


    internal static ProcessStartInfo BuildStartInfo(string command, string workingDirectory, bool windows)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = windows ? "powershell" : "/bin/sh",
            WorkingDirectory = workingDirectory,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8
        };

        if (windows)
        {
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-Command");


            startInfo.ArgumentList.Add(
                "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false); " +
                "$OutputEncoding = [System.Text.UTF8Encoding]::new($false); " +
                command);
        }
        else
        {
            startInfo.ArgumentList.Add("-c");
            startInfo.ArgumentList.Add(command);
        }

        return startInfo;
    }

    private static void CloseStandardInput(Process process)
    {
        try
        {
            process.StandardInput.Close();
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException or InvalidOperationException)
        {
        }
    }

    private async Task PumpAsync(TextReader reader, ChannelWriter<string> writer, CancellationToken ct)
    {
        try
        {
            await foreach (var line in ReadLinesAsync(reader, ct))
                await writer.WriteAsync(line, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (ChannelClosedException)
        {
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            logger.LogDebug(ex, "Local command output stopped");
        }
    }


    internal static async IAsyncEnumerable<string> ReadLinesAsync(
        TextReader reader,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var buffer = new char[ReadChunkChars];
        var line = new StringBuilder();
        var discarding = false;

        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var read = await reader.ReadAsync(buffer.AsMemory(), ct);
            if (read == 0)
                break;

            for (var i = 0; i < read; i++)
            {
                var c = buffer[i];

                if (c == '\n')
                {
                    if (!discarding)
                        yield return FinishLine(line);
                    line.Clear();
                    discarding = false;
                    continue;
                }

                if (discarding)
                    continue;

                if (line.Length >= MaxLineChars)
                {
                    yield return line.ToString();
                    line.Clear();
                    discarding = true;
                    continue;
                }

                line.Append(c);
            }
        }

        if (!discarding && line.Length > 0)
            yield return FinishLine(line);
    }

    private static string FinishLine(StringBuilder line)
    {
        if (line.Length > 0 && line[^1] == '\r')
            line.Length--;
        return line.ToString();
    }

    private void KillProcessTree(Process process)
    {
        try
        {
            if (!process.HasExited)
                process.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException
                                       or AggregateException)
        {
            logger.LogDebug(ex, "Could not kill the local command process tree");
        }
    }
}