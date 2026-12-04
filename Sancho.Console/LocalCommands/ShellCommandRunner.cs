using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Sancho.Console.LocalCommands;

/// <summary>
/// The one OS adapter for local commands: PowerShell on Windows,
/// <c>/bin/sh -c</c> elsewhere. It launches the shell, merges stdout/stderr in
/// arrival order, closes stdin so a prompting command sees EOF, and kills the
/// process tree on cancellation.
/// </summary>
internal sealed class ShellCommandRunner(ILogger<ShellCommandRunner> logger) : ILocalCommandRunner
{
    /// <summary>
    /// Hard bound on one line held in memory. It is deliberately the same size
    /// as the user-visible 64 KiB cap: a command that emits a huge line without
    /// a newline is emitted as a bounded prefix and the remainder is drained,
    /// so the adapter never buffers an arbitrarily long line.
    /// </summary>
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
            logger.LogWarning(ex, "Could not start a local command.");
            return new LocalCommandResult.FailedToStart(ex.Message);
        }

        using (process)
        {
            CloseStandardInput(process);

            var output = Channel.CreateBounded<string>(new BoundedChannelOptions(OutputBufferLines)
            {
                SingleReader = true,
                SingleWriter = false,
            });
            var stdout = PumpAsync(process.StandardOutput, output.Writer, ct);
            var stderr = PumpAsync(process.StandardError, output.Writer, ct);
            _ = Task.WhenAll(stdout, stderr).ContinueWith(
                _ => output.Writer.TryComplete(), TaskScheduler.Default);

            try
            {
                using var cancelRegistration = ct.Register(() => KillProcessTree(process));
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
                logger.LogDebug(ex, "Local command output stream closed.");
                // Only a confirmed exit is a Completed result; an unexpected
                // pipe failure while the child is still running is surfaced to
                // the lane rather than inventing an exit code.
                if (process.HasExited)
                    return new LocalCommandResult.Completed(process.ExitCode);
                throw;
            }
            finally
            {
                // A callback failure must not leave the shell running after the
                // lane moves on; this is a no-op when the child already exited.
                KillProcessTree(process);
            }
        }
    }

    /// <summary>
    /// Builds the deterministic start configuration. Redirected streams keep the
    /// workspace safe (raw-mode output can never reach the console); stdin is
    /// redirected so it can be closed immediately after start.
    /// </summary>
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
            StandardErrorEncoding = Encoding.UTF8,
        };

        if (windows)
        {
            startInfo.ArgumentList.Add("-NoProfile");
            startInfo.ArgumentList.Add("-NonInteractive");
            startInfo.ArgumentList.Add("-Command");
            // Redirection tells .NET how to decode the pipe; it does not make
            // Windows PowerShell write UTF-8. Set both output encodings before
            // the user's command so non-ASCII output survives.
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
            // The child already closed its end; nothing to do.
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
            logger.LogDebug(ex, "Local command output stopped.");
        }
    }

    /// <summary>
    /// Reads fixed-size chunks and yields newline-delimited lines. A line that
    /// reaches <see cref="MaxLineChars"/> is yielded once as a prefix and the
    /// remainder of that line is discarded while the reader keeps draining, so
    /// one enormous line cannot grow memory without bound.
    /// </summary>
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
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            // The child exited between the check and the kill, the platform
            // cannot kill a tree, or a descendant refused to die. Cleanup is
            // best-effort: cancellation must never fault the run or skip the
            // farewell.
            logger.LogDebug(ex, "Could not kill the local command process tree.");
        }
    }
}
