using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Agents;
using Sancho.Audio;
using Sancho.History;
using Sancho.Providers;
using Sancho.Shell;
using Sancho.Storage;
using Sancho.UI;

namespace Sancho.Tests;

public class QueuePanelTests
{
    [Fact]
    public void Lines_FiveMessages_ShowsAllOldestFirst()
    {
        var queue = new[] { "one", "two", "three", "four", "five" }
            .Select(text => new Message(MessageLabel.Typed, text))
            .ToList();

        var lines = QueuePanel.Lines(queue);

        Assert.Equal(
            new[] { "Me (typed): one", "Me (typed): two", "Me (typed): three", "Me (typed): four", "Me (typed): five" },
            lines.Select(line => line.Text));
        Assert.All(lines, line => Assert.Equal(HistoryLineStyle.Me, line.Style));
    }

    [Fact]
    public void Lines_SevenMessages_ShowsPlusThreeMoreThenTheNewestFour()
    {
        var queue = Enumerable.Range(1, 7).Select(number => new Message(MessageLabel.Typed, $"{number}")).ToList();

        var lines = QueuePanel.Lines(queue);

        Assert.Equal(new HistoryLine("+3 more", HistoryLineStyle.Dim), lines[0]);
        Assert.Equal(
            new[] { "Me (typed): 4", "Me (typed): 5", "Me (typed): 6", "Me (typed): 7" },
            lines.Skip(1).Select(line => line.Text));
        Assert.All(lines.Skip(1), line => Assert.Equal(HistoryLineStyle.Me, line.Style));
    }

    [Fact]
    public void Lines_OthersMessage_HasTheOthersStyle()
    {
        var queue = new[] { new Message(MessageLabel.Others, "yes"), new Message(MessageLabel.Typed, "no") };

        var lines = QueuePanel.Lines(queue);

        Assert.Equal(new[] { "Others: yes", "Me (typed): no" }, lines.Select(line => line.Text));
        Assert.Equal(new[] { HistoryLineStyle.Others, HistoryLineStyle.Me }, lines.Select(line => line.Style));
    }

    [Fact]
    public void Lines_EmptyQueue_IsEmpty()
    {
        Assert.Empty(QueuePanel.Lines([]));
    }

    [Fact]
    public void Lines_Speaking_AppendsOneLinePerSpeakingInput()
    {
        var queue = new[] { new Message(MessageLabel.Me, "hello") };

        var lines = QueuePanel.Lines(queue, [Input.Me]);

        Assert.Equal(new[] { "Me: hello", "Me: speaking…" }, lines.Select(line => line.Text));
        Assert.Equal(new[] { HistoryLineStyle.Me, HistoryLineStyle.Me }, lines.Select(line => line.Style));
    }

    [Fact]
    public void Lines_EmptyQueueWithOthersSpeaking_ShowsTheOthersSpeakingLine()
    {
        var lines = QueuePanel.Lines([], [Input.Others]);

        var line = Assert.Single(lines);
        Assert.Equal("Others: speaking…", line.Text);
        Assert.Equal(HistoryLineStyle.Others, line.Style);
    }

    [Fact]
    public void Panel_EmptyQueueWithOthersHeardAndSpeaking_IsVisibleWithOneLine()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = new AgentList(
            new AgentStore(home), home, [provider], new ShellCommandRunner(NullLogger<ShellCommandRunner>.Instance),
            new InlineMainThread(), TimeProvider.System, NullLogger<AgentList>.Instance);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        agents.ToggleMuted(agent, Input.Others);
        using var panel = new QueuePanel(agents);
        Assert.False(panel.Visible);

        agents.OnSpeechStarted(Input.Others);

        Assert.True(panel.Visible);
        Assert.Equal(1, panel.LineCount);

        agents.OnSpeechEnded(Input.Others, TimeProvider.System.GetTimestamp());
        Assert.False(panel.Visible);
    }

    [Fact]
    public void Lines_BothSpeaking_ShowsMeThenOthers()
    {
        var lines = QueuePanel.Lines([], [Input.Others, Input.Me]);

        Assert.Equal(new[] { "Me: speaking…", "Others: speaking…" }, lines.Select(line => line.Text));
        Assert.Equal(new[] { HistoryLineStyle.Me, HistoryLineStyle.Others }, lines.Select(line => line.Style));
    }

    [Fact]
    public void Lines_FourMessagesWithMeSpeaking_FitInFiveLines()
    {
        var queue = Enumerable.Range(1, 4).Select(number => new Message(MessageLabel.Typed, $"{number}")).ToList();

        var lines = QueuePanel.Lines(queue, [Input.Me]);

        Assert.Equal(
            new[] { "Me (typed): 1", "Me (typed): 2", "Me (typed): 3", "Me (typed): 4", "Me: speaking…" },
            lines.Select(line => line.Text));
    }

    [Fact]
    public void Lines_FiveMessagesWithMeSpeaking_ShowsPlusTwoMoreThenTheNewestFour()
    {
        var queue = Enumerable.Range(1, 5).Select(number => new Message(MessageLabel.Typed, $"{number}")).ToList();

        var lines = QueuePanel.Lines(queue, [Input.Me]);

        Assert.Equal(new HistoryLine("+2 more", HistoryLineStyle.Dim), lines[0]);
        Assert.Equal(
            new[] { "Me (typed): 3", "Me (typed): 4", "Me (typed): 5", "Me: speaking…" },
            lines.Skip(1).Select(line => line.Text));
        Assert.Equal(HistoryLineStyle.Me, lines[^1].Style);
    }
}
