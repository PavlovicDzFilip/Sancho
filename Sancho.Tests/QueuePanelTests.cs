using Sancho.History;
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
}
