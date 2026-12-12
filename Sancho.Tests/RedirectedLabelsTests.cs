using Sancho.Console;
using Xunit;

namespace Sancho.Tests;

[Collection("Console capture")]
public class RedirectedLabelsTests
{
    [Fact]
    public void MultipleAgentsPrefixEachChatLineWithTheDisplayName()
    {
        using var output = new StringWriter();
        using var display = new Display(
            [new AgentDescriptor("one", 1, "API"), new AgentDescriptor("two", 2, "Worker")],
            output,
            () => (80, 24),
            OutputMode.Plain,
            showRoster: true);

        display.AppendLine("one", "first reply");
        display.AppendLine("two", "second reply");

        Assert.Equal(
            $"[API] first reply{Environment.NewLine}[Worker] second reply{Environment.NewLine}",
            output.ToString());
    }

    [Fact]
    public void RenamedAgentUsesNewLabelForRedirectedOutput()
    {
        using var output = new StringWriter();
        using var display = new Display(
            [new AgentDescriptor("stable-id", 1, "Before"), new AgentDescriptor("other", 2, "Other")], output, () => (80, 24),
            OutputMode.Plain, showRoster: true);

        display.RenameAgent("stable-id", "After");
        display.AppendLine("stable-id", "reply");

        Assert.Equal($"[After] reply{Environment.NewLine}", output.ToString());
        Assert.Equal(["stable-id", "other"], display.AgentIds);
    }

    [Fact]
    public void OneAgentRemainsUnlabelled()
    {
        using var output = new StringWriter();
        using var display = new Display(
            [new AgentDescriptor("one", 1, "API")], output, () => (80, 24), OutputMode.Plain,
            showRoster: true);

        display.AppendLine("one", "reply");

        Assert.Equal($"reply{Environment.NewLine}", output.ToString());
    }

    [Fact]
    public void AlternatingStatusesAreDeduplicatedPerAgent()
    {
        using var output = new StringWriter();
        using var display = new Display(
            [new AgentDescriptor("one", 1, "API"), new AgentDescriptor("two", 2, "Worker")],
            output,
            () => (80, 24),
            OutputMode.Plain,
            showRoster: true);

        display.SetStatus("one", "ready", "ready", Display.HistoryColor.Ok);
        display.SetStatus("two", "ready", "ready", Display.HistoryColor.Ok);
        display.SetStatus("one", "ready", "ready", Display.HistoryColor.Ok);
        display.SetStatus("two", "working", "working", Display.HistoryColor.Warn);
        display.SetStatus("one", "ready", "ready", Display.HistoryColor.Ok);

        Assert.Equal(
            $"[API] ready{Environment.NewLine}[Worker] ready{Environment.NewLine}" +
            $"[Worker] working{Environment.NewLine}",
            output.ToString());
    }
}
