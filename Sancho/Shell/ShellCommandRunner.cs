using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;

namespace Sancho.Shell;

internal sealed class ShellCommandRunner(ILogger<ShellCommandRunner> logger)
{
    public const int MaxLines = 500;
    public const int MaxBytes = 64 * 1024;

    // PowerShell writes redirected output in the console's code page unless told otherwise, and Sancho reads UTF-8.
    // The setup has a line of its own, so error messages point at the user's command, on line 2.
    private const string EncodingSetup =
        "[Console]::OutputEncoding = [System.Text.UTF8Encoding]::new($false); $OutputEncoding = [System.Text.UTF8Encoding]::new($false)";

    // A CSI sequence runs up to the first character from 0x40 to 0x7E, an OSC sequence up to BEL or ESC \,
    // and any other ESC takes the character after it.
    private static readonly Regex EscapeSequence = new(@"\x1B\[.*?(?:[\x40-\x7E]|$)|\x1B\].*?(?:\x07|\x1B\\|$)|\x1B.?");

    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(1);

    public async Task<ShellCommandResult> RunAsync(string command, string directory, Action<string> onOutputLine, CancellationToken cancellationToken)
    {
        var shell = PathSearch.Find("pwsh") ?? "powershell.exe";
        var startInfo = new ProcessStartInfo(shell)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            // The Shell command gets a hidden console of its own, so a Ctrl+C pressed in Sancho never reaches it; only Sancho stops it.
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-Command");
        startInfo.ArgumentList.Add(EncodingSetup + "\n" + command);

        Process? started;
        try
        {
            started = Process.Start(startInfo);
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
        {
            logger.LogWarning(exception, "Could not start {Shell} in {Directory}", shell, directory);
            throw;
        }

        using var process = started ?? throw new InvalidOperationException("PowerShell did not start.");
        logger.LogInformation("Running shell command {Command} in {Directory}", command, directory);

        // The Shell command gets no keyboard input, so anything that reads input sees its end instead of waiting.
        process.StandardInput.Close();

        var gate = new object();
        var kept = new List<string>();
        var keptBytes = 0;
        var linesCut = 0;

        void Collect(string rawLine)
        {
            var line = Sanitize(rawLine);
            lock (gate)
            {
                // The 1 is the '\n' that joins this line to the one before it.
                var bytes = Encoding.UTF8.GetByteCount(line) + (kept.Count > 0 ? 1 : 0);
                if (linesCut > 0 || kept.Count >= MaxLines || keptBytes + bytes > MaxBytes)
                {
                    linesCut++;
                    return;
                }

                kept.Add(line);
                keptBytes += bytes;

                // Calling onOutputLine under the lock means it is never called from two threads at once.
                onOutputLine(line);
            }
        }

        using var reading = new CancellationTokenSource();
        var stdout = ReadLinesAsync(process.StandardOutput, Collect, reading.Token);
        var stderr = ReadLinesAsync(process.StandardError, Collect, reading.Token);

        int? exitCode;
        try
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            exitCode = process.ExitCode;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Killed here rather than in a cancellation callback: the callback can be dropped before it runs if this method finishes first.
            KillProcessTree(process);
            exitCode = null;
        }

        // A program the Shell command started can keep the output open after PowerShell exits: Notepad until it closes,
        // or one started in the background. The Shell command is done when PowerShell is, so their output is read only a moment longer.
        reading.CancelAfter(DrainTimeout);
        await Task.WhenAll(stdout, stderr).ConfigureAwait(false);

        // Both reads have finished, so nothing else adds to kept.
        return new ShellCommandResult(string.Join('\n', kept), linesCut, exitCode);
    }

    // The process may have exited already, so a failed kill is logged rather than thrown.
    private void KillProcessTree(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
        {
            logger.LogDebug(exception, "Could not stop the process tree of a shell command");
        }
    }

    private static async Task ReadLinesAsync(StreamReader reader, Action<string> onLine, CancellationToken readingToken)
    {
        var buffer = new char[4096];
        var line = new StringBuilder();
        try
        {
            int count;
            while ((count = await reader.ReadAsync(buffer.AsMemory(), readingToken).ConfigureAwait(false)) > 0)
            {
                var start = 0;
                for (var index = 0; index < count; index++)
                {
                    // Only '\n' ends a line: progress output redraws with a lone '\r', which Sanitize handles.
                    if (buffer[index] == '\n')
                    {
                        line.Append(buffer, start, index - start);
                        onLine(line.ToString());
                        line.Clear();
                        start = index + 1;
                    }
                }

                // A line can continue into the next chunk, so its text so far waits in the builder until its '\n' comes.
                line.Append(buffer, start, count - start);
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The stream closes when the process is killed, and reading is cancelled when it stops early.
        }

        if (line.Length > 0)
        {
            onLine(line.ToString());
        }
    }

    private static string Sanitize(string line)
    {
        // A progress bar redraws its line with a lone '\r'; a terminal would show the last state.
        var text = line.TrimEnd('\r');
        text = text[(text.LastIndexOf('\r') + 1)..];
        text = EscapeSequence.Replace(text, string.Empty).Replace("\t", "    ");
        text = new string(text.Where(character => character >= 0x20 && (character < 0x7F || character > 0x9F)).ToArray());

        // PowerShell pads table rows with trailing spaces, which would wrap into blank rows on screen.
        return text.TrimEnd();
    }
}
