namespace Sancho.History;

internal static class HistoryView
{
    public static IReadOnlyList<HistoryLine> Lines(
        IEnumerable<HistoryEvent> events,
        string? runningShellCommand = null,
        IReadOnlyList<string>? runningShellCommandOutput = null,
        IEnumerable<string>? waitingShellCommands = null)
    {
        var historyEvents = events.ToList();
        var finishes = new Dictionary<string, ToolCallFinished>();
        foreach (var finished in historyEvents.OfType<ToolCallFinished>())
        {
            finishes.TryAdd(finished.Id, finished);
        }

        var lines = new List<HistoryLine>();
        foreach (var historyEvent in historyEvents)
        {
            switch (historyEvent)
            {
                case TurnStarted turnStarted:
                    StartBlock(lines);
                    foreach (var message in turnStarted.Messages)
                    {
                        lines.Add(new HistoryLine($"{MessageLabelText(message.Label)}: {message.Text.ReplaceLineEndings(" ")}", HistoryLineStyle.Normal));
                    }

                    break;
                case AgentAnswered agentAnswered when agentAnswered.Text.Trim() != ".":
                    AddText(lines, agentAnswered.Text, HistoryLineStyle.Normal);
                    break;
                case ToolCallStarted toolCallStarted:
                    lines.Add(ToolCallLine(toolCallStarted, finishes));
                    break;
                case TurnEnded turnEnded:
                    AddTurnEnded(lines, turnEnded);
                    break;
                case ShellCommandRan shellCommandRan:
                    StartBlock(lines);
                    AddShellCommandRan(lines, shellCommandRan);
                    break;
                case ConversationStarted:
                    StartBlock(lines);
                    lines.Add(new HistoryLine("New conversation", HistoryLineStyle.Dim));
                    break;
                case Notice notice:
                    StartBlock(lines);
                    AddText(lines, notice.Text, notice.IsError ? HistoryLineStyle.Error : HistoryLineStyle.Dim);
                    break;
                // A ToolCallFinished is shown on its ToolCallStarted's line.
                case ToolCallFinished:
                    break;
            }
        }

        if (runningShellCommand is not null)
        {
            StartBlock(lines);
            lines.Add(new HistoryLine($"! {runningShellCommand}", HistoryLineStyle.Normal));
            AddText(lines, string.Join('\n', runningShellCommandOutput ?? []), HistoryLineStyle.Normal);
        }

        foreach (var command in waitingShellCommands ?? [])
        {
            StartBlock(lines);
            lines.Add(new HistoryLine($"! {command}  (waiting)", HistoryLineStyle.Dim));
        }

        return lines;
    }

    private static string MessageLabelText(MessageLabel label) => label switch
    {
        MessageLabel.Me => "Me",
        MessageLabel.Others => "Others",
        MessageLabel.Typed => "Me (typed)",
        _ => throw new ArgumentOutOfRangeException(nameof(label)),
    };

    private static HistoryLine ToolCallLine(ToolCallStarted toolCallStarted, Dictionary<string, ToolCallFinished> finishes)
    {
        var summary = string.IsNullOrEmpty(toolCallStarted.Summary) ? "" : $"  {toolCallStarted.Summary.ReplaceLineEndings(" ")}";
        var outcome = finishes.TryGetValue(toolCallStarted.Id, out var finished)
            ? (finished.Succeeded ? " ✓" : " ✗")
            : " …";
        return new HistoryLine($"⚙ {toolCallStarted.Tool}{summary}{outcome}", HistoryLineStyle.Dim);
    }

    private static void AddTurnEnded(List<HistoryLine> lines, TurnEnded turnEnded)
    {
        if (turnEnded.Outcome == TurnOutcome.Interrupted)
        {
            lines.Add(new HistoryLine("(interrupted)", HistoryLineStyle.Dim));
        }
        else if (turnEnded.Outcome == TurnOutcome.Failed)
        {
            if (string.IsNullOrWhiteSpace(turnEnded.Error))
            {
                lines.Add(new HistoryLine("Turn failed", HistoryLineStyle.Error));
            }
            else
            {
                AddText(lines, turnEnded.Error, HistoryLineStyle.Error);
            }
        }
    }

    private static void AddShellCommandRan(List<HistoryLine> lines, ShellCommandRan shellCommandRan)
    {
        lines.Add(new HistoryLine($"! {shellCommandRan.Command}", HistoryLineStyle.Normal));
        AddText(lines, shellCommandRan.Output, HistoryLineStyle.Normal);
        if (shellCommandRan.LinesCut == 1)
        {
            lines.Add(new HistoryLine("(1 more line cut)", HistoryLineStyle.Dim));
        }
        else if (shellCommandRan.LinesCut > 1)
        {
            lines.Add(new HistoryLine($"({shellCommandRan.LinesCut} more lines cut)", HistoryLineStyle.Dim));
        }

        if (shellCommandRan.ExitCode is null)
        {
            lines.Add(new HistoryLine("(interrupted)", HistoryLineStyle.Dim));
        }
        else if (shellCommandRan.ExitCode != 0)
        {
            lines.Add(new HistoryLine($"exit {shellCommandRan.ExitCode}", HistoryLineStyle.Dim));
        }
    }

    private static void AddText(List<HistoryLine> lines, string text, HistoryLineStyle style) =>
        lines.AddRange(TextLines(text).Select(line => new HistoryLine(line, style)));

    private static void StartBlock(List<HistoryLine> lines)
    {
        if (lines.Count > 0)
        {
            lines.Add(new HistoryLine("", HistoryLineStyle.Normal));
        }
    }

    private static List<string> TextLines(string text)
    {
        var all = text.Split('\n').Select(line => line.TrimEnd('\r')).ToList();
        var start = 0;
        var end = all.Count;
        while (start < end && string.IsNullOrWhiteSpace(all[start]))
        {
            start++;
        }

        while (end > start && string.IsNullOrWhiteSpace(all[end - 1]))
        {
            end--;
        }

        return all.GetRange(start, end - start);
    }
}
