using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Sancho.Providers;

// A Provider CLI that Sancho started: JSON lines in on stdin and out on stdout, with stderr going to Sancho's log.
internal sealed class ProviderProcess : IDisposable
{
    private static readonly TimeSpan DrainTimeout = TimeSpan.FromSeconds(1);

    private readonly string _executable;
    private readonly Process _process;
    private readonly ILogger _logger;
    private readonly Channel<string> _lines = Channel.CreateUnbounded<string>();
    private volatile string? _lastErrorLine;
    private int _disposed;

    private ProviderProcess(string executable, Process process, ILogger logger)
    {
        _executable = executable;
        _process = process;
        _logger = logger;

        var errors = Task.Run(() => ReadErrorsAsync());
        _ = Task.Run(() => ReadOutputAsync(errors));
    }

    // Throws Win32Exception or InvalidOperationException when the process can't start.
    public static ProviderProcess Start(string executable, IEnumerable<string> arguments, string directory, ILogger logger)
    {
        var startInfo = new ProcessStartInfo(executable)
        {
            WorkingDirectory = directory,
            UseShellExecute = false,
            // A hidden console of its own, so a Ctrl+C pressed in Sancho never reaches it; only Sancho stops it.
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // No byte order mark: one would break the first JSON line.
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = new UTF8Encoding(false),
            StandardErrorEncoding = new UTF8Encoding(false),
        };
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        var process = Process.Start(startInfo) ?? throw new InvalidOperationException($"{executable} did not start.");
        process.StandardInput.NewLine = "\n";
        return new ProviderProcess(executable, process, logger);
    }

    // stdout, one line at a time. Completes when stdout has ended and stderr has been read to its end, or for at most a second more.
    public ChannelReader<string> Lines => _lines.Reader;

    // The last non-blank stderr line, for the error shown when the process stops unexpectedly.
    public string? LastErrorLine => _lastErrorLine;

    public bool HasExited
    {
        get
        {
            try
            {
                return _process.HasExited;
            }
            catch (InvalidOperationException)
            {
                // Thrown once Dispose has run.
                return true;
            }
        }
    }

    // Never throws: a line written to a process that has gone is lost, and only logged.
    public async Task WriteLineAsync(string line)
    {
        try
        {
            await _process.StandardInput.WriteLineAsync(line).ConfigureAwait(false);
            await _process.StandardInput.FlushAsync().ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _logger.LogDebug(exception, "Could not write a line to {Executable}", Path.GetFileName(_executable));
        }
    }

    // Ends stdin, for a Provider that reads all of its input before it starts. Never throws, like WriteLineAsync.
    public void CloseInput()
    {
        try
        {
            _process.StandardInput.Close();
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or InvalidOperationException)
        {
            _logger.LogDebug(exception, "Could not close the input of {Executable}", Path.GetFileName(_executable));
        }
    }

    // Drops lines that came after the previous Turn ended.
    public void DiscardWaitingLines()
    {
        while (_lines.Reader.TryRead(out _))
        {
        }
    }

    // Kills the process tree if it is still running. Safe to call more than once, from any thread.
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) == 1)
        {
            return;
        }

        if (!HasExited)
        {
            try
            {
                _process.Kill(entireProcessTree: true);
            }
            catch (Exception exception) when (exception is InvalidOperationException or Win32Exception or NotSupportedException or AggregateException)
            {
                // The process may have exited already, so a failed kill is logged rather than thrown.
                _logger.LogDebug(exception, "Could not stop the process tree of {Executable}", Path.GetFileName(_executable));
            }
        }

        _process.Dispose();
    }

    private async Task ReadOutputAsync(Task errors)
    {
        try
        {
            try
            {
                string? line;
                while ((line = await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false)) is not null)
                {
                    _lines.Writer.TryWrite(line);
                }
            }
            catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException)
            {
                // The stream closes when the process is killed or disposed.
            }

            // A program the Provider started can keep stderr open after the Provider exits, so stderr gets one second at most.
            await Task.WhenAny(errors, Task.Delay(DrainTimeout)).ConfigureAwait(false);
        }
        finally
        {
            _lines.Writer.TryComplete();
        }
    }

    private async Task ReadErrorsAsync()
    {
        try
        {
            string? line;
            while ((line = await _process.StandardError.ReadLineAsync().ConfigureAwait(false)) is not null)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                _logger.LogWarning("{Executable}: {Line}", Path.GetFileName(_executable), line);
                _lastErrorLine = line;
            }
        }
        catch (Exception exception) when (exception is IOException or ObjectDisposedException or OperationCanceledException)
        {
            // The stream closes when the process is killed or disposed.
        }
    }
}
