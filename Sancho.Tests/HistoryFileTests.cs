using Sancho.History;

namespace Sancho.Tests;

public class HistoryFileTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 16, 14, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Load_AfterAppendingOneOfEachEvent_ReturnsThemInOrder()
    {
        using var temporary = new TemporaryDirectory();
        var path = NewPath(temporary);
        var history = new HistoryFile(path);
        HistoryEvent[] events =
        [
            new ConversationStarted(Start, "conversation-1"),
            new TurnStarted(Start.AddSeconds(1), [new Message(MessageLabel.Me, "Café ✓"), new Message(MessageLabel.Typed, "list the files")]),
            new AgentAnswered(Start.AddSeconds(2), "Two files, é ✓."),
            new ToolCallStarted(Start.AddSeconds(3), "t1", "Bash", "ls"),
            new ToolCallFinished(Start.AddSeconds(4), "t1", true),
            new ShellCommandRan(Start.AddSeconds(5), "ping -n 30 127.0.0.1", "a\nb", null, 0),
            new TurnEnded(Start.AddSeconds(6), TurnOutcome.Failed, "Login expired."),
        ];
        foreach (var historyEvent in events)
        {
            history.Append(historyEvent);
        }

        var loaded = new HistoryFile(path).Load(Start.AddMinutes(1));

        Assert.Equivalent(events, loaded, strict: true);
    }

    [Fact]
    public void Load_TurnWithoutTurnEnded_ClosesItAsInterrupted()
    {
        using var temporary = new TemporaryDirectory();
        var path = NewPath(temporary);
        var history = new HistoryFile(path);
        history.Append(new TurnStarted(Start, [new Message(MessageLabel.Me, "hello")]));
        history.Append(new AgentAnswered(Start.AddSeconds(1), "Working."));
        var closed = Start.AddMinutes(5);

        var loaded = new HistoryFile(path).Load(closed);

        Assert.Equal(3, loaded.Count);
        Assert.Equal(new TurnEnded(closed, TurnOutcome.Interrupted, null), loaded[^1]);
        Assert.Equivalent(loaded, new HistoryFile(path).Load(closed.AddMinutes(1)), strict: true);
    }

    [Fact]
    public void Load_FinishedTurn_AddsNothing()
    {
        using var temporary = new TemporaryDirectory();
        var path = NewPath(temporary);
        var history = new HistoryFile(path);
        history.Append(new TurnStarted(Start, [new Message(MessageLabel.Me, "hello")]));
        history.Append(new AgentAnswered(Start.AddSeconds(1), "Hi."));
        history.Append(new TurnEnded(Start.AddSeconds(2), TurnOutcome.Completed, null));
        var before = File.ReadAllText(path);

        var loaded = new HistoryFile(path).Load(Start.AddMinutes(5));

        Assert.Equal(3, loaded.Count);
        Assert.Equal(before, File.ReadAllText(path));
    }

    [Fact]
    public void Load_NoFile_ReturnsNoEvents()
    {
        using var temporary = new TemporaryDirectory();
        var path = NewPath(temporary);

        var loaded = new HistoryFile(path).Load(Start);

        Assert.Empty(loaded);
        Assert.False(File.Exists(path));
    }

    [Fact]
    public void Load_LastLineCutShort_SkipsItAndTheNextAppendIsReadable()
    {
        using var temporary = new TemporaryDirectory();
        var path = NewPath(temporary);
        var history = new HistoryFile(path);
        history.Append(new ConversationStarted(Start, "conversation-1"));
        history.Append(new AgentAnswered(Start.AddSeconds(1), "First."));
        File.AppendAllText(path, "{\"type\":\"agentAns");

        Assert.Equal(2, history.Load(Start).Count);
        history.Append(new AgentAnswered(Start.AddSeconds(2), "Second."));

        var reloaded = new HistoryFile(path).Load(Start);
        Assert.Equal(3, reloaded.Count);
        Assert.Equal(new AgentAnswered(Start.AddSeconds(2), "Second."), reloaded[^1]);
    }

    [Fact]
    public void Append_FilePassesOneMegabyte_KeepsWholeEntriesAndEndsUnder750Kilobytes()
    {
        using var temporary = new TemporaryDirectory();
        var path = NewPath(temporary);
        var history = new HistoryFile(path);
        var appended = new List<HistoryEvent>();
        var sizeAfterTrim = -1L;

        void AppendEntry(params HistoryEvent[] entry)
        {
            foreach (var historyEvent in entry)
            {
                var before = FileLength(path);
                history.Append(historyEvent);
                appended.Add(historyEvent);
                if (FileLength(path) < before)
                {
                    sizeAfterTrim = FileLength(path);
                }
            }
        }

        var turn = 0;
        while (sizeAfterTrim < 0)
        {
            turn++;
            Assert.True(turn < 2_000, "The history file never shrank.");
            AppendEntry(
                new TurnStarted(Start, [new Message(MessageLabel.Me, $"Question {turn}")]),
                new AgentAnswered(Start, $"Answer {turn} ".PadRight(2_000, 'x')),
                new TurnEnded(Start, TurnOutcome.Completed, null));
            if (sizeAfterTrim < 0 && turn % 3 == 0)
            {
                AppendEntry(new ShellCommandRan(Start, $"echo {turn}", "done", 0, 0));
            }
        }

        // The Append that trims the file can be in the middle of a Turn, and the rest of that Turn is written after it,
        // so the size is checked right after the trim.
        Assert.True(sizeAfterTrim < HistoryFile.TrimToBelowBytes);

        var loaded = new HistoryFile(path).Load(Start);

        Assert.True(loaded[0] is TurnStarted or ShellCommandRan);
        for (var index = 0; index < loaded.Count; index++)
        {
            if (loaded[index] is TurnStarted)
            {
                var next = loaded.Skip(index + 1).FirstOrDefault(historyEvent => historyEvent is TurnStarted or TurnEnded);
                Assert.IsType<TurnEnded>(next);
            }
        }

        Assert.Equal(appended[^1], loaded[^1]);
        Assert.StartsWith($"Answer {turn} ", loaded.OfType<AgentAnswered>().Last().Text);
    }

    private static string NewPath(TemporaryDirectory temporary) =>
        Path.Combine(temporary.Path, "history", $"{Guid.NewGuid()}.jsonl");

    private static long FileLength(string path) => File.Exists(path) ? new FileInfo(path).Length : 0;
}
