using System.Diagnostics;
using System.Text;
using Sancho.Console.UI;

namespace Sancho.Console.LocalCommands;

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

    internal async Task RunAsync(string command, string workingDirectory, CancellationToken ct)
    {
        _display.AppendLine(_agentId, $"!{command}", Display.HistoryColor.Dim);

        var lines = 0;
        var bytes = 0;
        var truncated = false;

        void OnOutputLine(string raw)
        {
            if (truncated)
                return;

            var line = Sanitize(raw);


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

                break;
            default:
                throw new UnreachableException($"Unhandled local command result: {result.GetType().Name}");
        }
    }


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


    private static int SkipEscape(string text, int escapeIndex)
    {
        var next = escapeIndex + 1;
        if (next >= text.Length)
            return escapeIndex;

        var introducer = text[next];
        switch (introducer)
        {
            case '[':

                for (var i = next + 1; i < text.Length; i++)
                {
                    if (text[i] >= 0x40 && text[i] <= 0x7e)
                        return i;
                }

                return text.Length - 1;

            case ']':

                for (var i = next + 1; i < text.Length; i++)
                {
                    if (text[i] == '\a')
                        return i;
                    if (text[i] == '\u001b' && i + 1 < text.Length && text[i + 1] == '\\')
                        return i + 1;
                }

                return text.Length - 1;

            default:

                return next;
        }
    }
}