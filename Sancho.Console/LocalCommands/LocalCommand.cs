using System.Diagnostics;
using System.Text;

namespace Sancho.Console.LocalCommands;

/// <summary>
/// Presents one local command in one agent's chat: the dim prefix echo,
/// sanitised and capped output lines, and an optional dim exit or start-failure
/// line. It owns no process, queue or agent state; the injected runner is the
/// only way it reaches the OS.
/// </summary>
internal sealed class LocalCommand
{
    internal const int MaxLines = 500;
    internal const int MaxBytes = 64 * 1024;

    private readonly ILocalCommandRunner _runner;
    private readonly Display _display;
    private readonly string _agentId;

    internal LocalCommand(ILocalCommandRunner runner, Display display, string agentId)
    {
        _runner = runner;
        _display = display;
        _agentId = agentId;
    }

    /// <summary>Targets the selected pane; the one-implicit-pane compatibility seam.</summary>
    internal LocalCommand(ILocalCommandRunner runner, Display display)
        : this(runner, display, display.SelectedAgentId)
    {
    }

    internal async Task RunAsync(string command, string workingDirectory, CancellationToken ct)
    {
        // The command is the trimmed '!' payload; the binding prefix is added here.
        _display.AppendLine(_agentId, $"!{command}", Display.HistoryColor.Dim);

        var lines = 0;
        var bytes = 0;
        var truncated = false;

        void OnOutputLine(string raw)
        {
            if (truncated)
                return;

            var line = Sanitize(raw);
            // Count the '\n' that separates this line from the previous one; the
            // first line has no leading separator, so content of exactly
            // MaxBytes still renders.
            var lineBytes = Encoding.UTF8.GetByteCount(line) + (lines > 0 ? 1 : 0);
            if (lines >= MaxLines || bytes + lineBytes > MaxBytes)
            {
                _display.AppendLine(_agentId, "↳ output truncated", Display.HistoryColor.Dim);
                truncated = true;
                return;
            }

            lines++;
            bytes += lineBytes;
            _display.AppendLine(_agentId, line);
        }

        var result = await _runner.RunAsync(command, workingDirectory, OnOutputLine, ct);

        switch (result)
        {
            case LocalCommandResult.Completed { ExitCode: 0 }:
                break;
            case LocalCommandResult.Completed completed:
                _display.AppendLine(_agentId, $"↳ exit {completed.ExitCode}", Display.HistoryColor.Dim);
                break;
            case LocalCommandResult.FailedToStart failed:
                _display.AppendLine(_agentId, $"⚠ Could not start command: {failed.Message}");
                break;
            case LocalCommandResult.Cancelled:
                // Shutdown: render nothing after the cancellation, including no exit line.
                break;
            default:
                throw new UnreachableException($"Unhandled local command result: {result.GetType().Name}");
        }
    }

    /// <summary>
    /// Removes anything that could corrupt the workspace on its way to chat:
    /// tabs expand, CSI/OSC/other escape sequences disappear, carriage returns
    /// are dropped, and remaining C0/C1 controls are removed. The display never
    /// sees an escape byte from a child.
    /// </summary>
    internal static string Sanitize(string line)
    {
        var sanitized = new StringBuilder(line.Length);
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\t')
            {
                sanitized.Append("    ");
                continue;
            }

            if (c == '\u001b')
            {
                i = SkipEscape(line, i);
                continue;
            }

            if (c < 0x20 || (c >= 0x7f && c <= 0x9f))
                continue;

            sanitized.Append(c);
        }

        return sanitized.ToString();
    }

    /// <summary>
    /// Returns the index of the last character of the escape sequence starting
    /// at <paramref name="escapeIndex"/> (the caller's loop advances past it).
    /// </summary>
    private static int SkipEscape(string text, int escapeIndex)
    {
        var next = escapeIndex + 1;
        if (next >= text.Length)
            return escapeIndex;

        var introducer = text[next];
        if (introducer == '[')
        {
            // CSI: parameter/intermediate bytes, then one final byte 0x40..0x7E.
            for (var i = next + 1; i < text.Length; i++)
            {
                if (text[i] >= 0x40 && text[i] <= 0x7e)
                    return i;
            }

            return text.Length - 1;
        }

        if (introducer == ']')
        {
            // OSC: terminated by BEL or ST (ESC \).
            for (var i = next + 1; i < text.Length; i++)
            {
                if (text[i] == '\a')
                    return i;
                if (text[i] == '\u001b' && i + 1 < text.Length && text[i + 1] == '\\')
                    return i + 1;
            }

            return text.Length - 1;
        }

        // Any other escape: drop the introducer with it.
        return next;
    }
}
