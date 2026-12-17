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
        var shownAboveTurn = new HashSet<int>();
        for (var index = 0; index < historyEvents.Count; index++)
        {
            if (shownAboveTurn.Contains(index))
            {
                continue;
            }

            switch (historyEvents[index])
            {
                case TurnStarted turnStarted:
                    // Codex and Cursor Agent name a new Conversation during its first Turn; its line goes above the Turn's Messages,
                    // as for Claude Code.
                    if (IndexOfConversationStartedInTurn(historyEvents, index) is { } conversationIndex)
                    {
                        AddNewConversation(lines);
                        shownAboveTurn.Add(conversationIndex);
                    }

                    StartBlock(lines);
                    foreach (var message in turnStarted.Messages)
                    {
                        lines.Add(MessageLine(message));
                    }

                    break;
                case AgentAnswered agentAnswered when agentAnswered.Text.Trim() != ".":
                    AddText(lines, agentAnswered.Text, HistoryLineStyle.Agent);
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
                    AddNewConversation(lines);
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

    // Me's Messages, typed or spoken, share Me's colour.
    internal static HistoryLine MessageLine(Message message) =>
        new(message.LabelledText, message.Label == MessageLabel.Others ? HistoryLineStyle.Others : HistoryLineStyle.Me);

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

    private static void AddNewConversation(List<HistoryLine> lines)
    {
        StartBlock(lines);
        lines.Add(new HistoryLine("New conversation", HistoryLineStyle.Dim));
    }

    private static int? IndexOfConversationStartedInTurn(List<HistoryEvent> historyEvents, int turnStartedIndex)
    {
        for (var index = turnStartedIndex + 1; index < historyEvents.Count; index++)
        {
            if (historyEvents[index] is TurnStarted or TurnEnded)
            {
                break;
            }

            if (historyEvents[index] is ConversationStarted)
            {
                return index;
            }
        }

        return null;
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
