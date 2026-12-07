using Sancho.Console;
using Sancho.Console.Cli;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The push-only pane API: the descriptor overload reproduces the legacy
/// one-implicit-pane frame exactly, and a push to a non-selected pane retains
/// its lines without repainting until that pane is selected.
/// </summary>
public class AgentPaneDisplayTests
{
    private static readonly IReadOnlyList<string> Help =
        WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true);

    [Fact]
    public void NextAgentSelectionWrapsAndIgnoresSingleAgent()
    {
        using var display = new Display(
            [new AgentDescriptor("first", 1, "first"), new AgentDescriptor("second", 2, "second")],
            new StringWriter(), () => (80, 24), OutputMode.Plain, () => false, showRoster: true);

        display.SelectNextAgent();
        Assert.Equal("second", display.SelectedAgentId);

        display.SelectNextAgent();
        Assert.Equal("first", display.SelectedAgentId);

        display.RemoveAgent("second", "first");
        display.SelectNextAgent();
        Assert.Equal("first", display.SelectedAgentId);
    }

    [Fact]
    public void RosterRowsShowOnlyNameAndSubscribedAudioStates()
    {
        var descriptors = new[]
        {
            new AgentDescriptor("api", 1, "api"),
            new AgentDescriptor("web", 2, "web"),
            new AgentDescriptor("third", 3, "third"),
        };
        using var display = new Display(
            descriptors, new StringWriter(), () => (80, 24), OutputMode.Interactive,
            () => true, showRoster: true);
        display.SetAgentRow("api", new AgentRowState(false, OthersSubscription.NotSubscribed));
        display.SetAgentRow("web", new AgentRowState(true, OthersSubscription.Live));
        display.SetAgentRow("third", new AgentRowState(false, OthersSubscription.Muted));

        display.Start(Help);

        var api = Assert.Single(display.LastFrame, row => row.Contains("api"));
        var web = Assert.Single(display.LastFrame, row => row.Contains("web"));
        var third = Assert.Single(display.LastFrame, row => row.Contains("third"));
        Assert.Contains("▸api", api);
        Assert.Contains("🎤", api);
        Assert.DoesNotContain("🔊", api);
        Assert.DoesNotContain("🔇", api);
        Assert.DoesNotContain("–", api);
        Assert.Contains("web 🔇 🔊", web);
        Assert.Contains("third 🎤 🔇", third);
        foreach (var row in new[] { api, web, third })
        {
            Assert.DoesNotContain("Ready", row);
            Assert.DoesNotContain("Working", row);
            Assert.DoesNotContain("Error", row);
            Assert.DoesNotContain("Stopped", row);
            Assert.DoesNotContain("●", row);
            Assert.DoesNotContain("…", row);
            Assert.DoesNotContain("!", row);
            Assert.DoesNotContain("■", row);
        }
        Assert.DoesNotContain("1 api", api);
        Assert.DoesNotContain("2 web", web);
        Assert.DoesNotContain("3 third", third);
    }

    [Fact]
    public void RenamingPaneUpdatesVisibleNameWithoutChangingRoutingId()
    {
        using var display = new Display(
            [new AgentDescriptor("stable-id", 1, "Before")], new StringWriter(),
            () => (80, 24), OutputMode.Interactive, () => true, showRoster: true);
        display.Start(Help);

        display.RenameAgent("stable-id", "After");

        Assert.Equal(["stable-id"], display.AgentIds);
        Assert.Equal("stable-id", display.SelectedAgentId);
        Assert.Contains(display.LastFrame, row => row.Contains("After"));
        Assert.DoesNotContain(display.LastFrame, row => row.Contains("Before"));
    }

    [Fact]
    public void SelectingAgentNearTheViewportBoundaryKeepsItsRowVisible()
    {
        var descriptors = Enumerable.Range(0, 20)
            .Select(index => new AgentDescriptor($"agent-{index}", index + 1, $"agent-{index}"))
            .ToArray();
        using var display = new Display(
            descriptors, new StringWriter(), () => (80, 24), OutputMode.Interactive,
            () => true, showRoster: true);
        display.Start(Help);

        for (var index = 0; index < 15; index++)
            display.SelectNextAgent();

        Assert.Equal("agent-15", display.SelectedAgentId);
        Assert.Contains(display.LastFrame, row => row.Contains("▸agent-15"));
    }

    [Fact]
    public void EmptyRosterShowsTheNewAgentRow()
    {
        using var display = new Display(
            [], new StringWriter(), () => (80, 24), OutputMode.Interactive, () => true, showRoster: true);

        display.Start(Help);

        Assert.False(display.HasAgents);
        Assert.Contains(display.LastFrame, row => row.Contains("Agents"));
        Assert.Contains(display.LastFrame, row => row.Contains("+ New Agent"));
        Assert.Contains(display.LastFrame, row => row.Contains("Help"));
    }

    [Fact]
    public void DescriptorOverloadAndLegacyConstructorRenderTheSameFrame()
    {
        (int, int) size = (80, 24);

        using var legacyWriter = new StringWriter();
        using var legacy = new Display(legacyWriter, () => size, OutputMode.Interactive, () => true);
        legacy.Start(Help);
        legacy.History.AppendLine("one");
        legacy.History.AppendLine("two");
        legacy.Transcript.Set(
            [new Display.TranscriptLine("queued")], currentDelta: "live", hint: "hint",
            hintColor: Display.HistoryColor.Dim);
        legacy.Transcript.SetStatus("status", "status", Display.HistoryColor.Ok);
        legacy.InputRow.Append('h');

        using var paneWriter = new StringWriter();
        using var pane = new Display(
            [new AgentDescriptor("agent", 1, "agent")], paneWriter, () => size,
            OutputMode.Interactive, () => true);
        pane.Start(Help);
        pane.AppendLine("agent", "one");
        pane.AppendLine("agent", "two");
        pane.SetTranscript(
            "agent", [new Display.TranscriptLine("queued")], "live", "hint", Display.HistoryColor.Dim);
        pane.SetStatus("agent", "status", "status", Display.HistoryColor.Ok);
        pane.InputRow.Append('h');

        Assert.Equal(legacy.LastFrame.ToArray(), pane.LastFrame.ToArray());
    }

    [Fact]
    public void PushToANonSelectedPaneDoesNotRepaintUntilSelected()
    {
        (int, int) size = (80, 24);
        using var writer = new StringWriter();
        using var display = new Display(
            [new AgentDescriptor("first", 1, "first"), new AgentDescriptor("second", 2, "second")],
            writer, () => size, OutputMode.Interactive, () => true);
        display.Start(Help);

        Assert.Equal("first", display.SelectedAgentId);
        Assert.Equal(["first", "second"], display.AgentIds);
        var before = display.LastFrame.ToArray();

        display.AppendLine("second", "hidden until selected");

        Assert.Equal(before, display.LastFrame.ToArray());
        Assert.DoesNotContain(
            display.History.Lines, line => line.Text == "hidden until selected");

        display.SelectAgent("second");

        Assert.Equal("second", display.SelectedAgentId);
        Assert.Contains(display.LastFrame, row => row.Contains("hidden until selected"));
    }

    [Fact]
    public void DraftIsRetainedIndependentlyForEachAgent()
    {
        using var display = new Display(
            [new AgentDescriptor("first", 1, "first"), new AgentDescriptor("second", 2, "second")],
            new StringWriter(), () => (80, 24), OutputMode.Plain, () => false, showRoster: true);

        display.InputRow.Append('a');
        display.SelectAgent("second");
        Assert.Equal("", display.InputRow.Draft);
        display.InputRow.Append('b');

        display.SelectAgent("first");
        Assert.Equal("a", display.InputRow.Draft);
        display.SelectAgent("second");
        Assert.Equal("b", display.InputRow.Draft);
    }

    [Fact]
    public void NonSelectedPaneFoldsOnlyWhenSelected()
    {
        using var display = new Display(
            [new AgentDescriptor("first", 1, "first"), new AgentDescriptor("second", 2, "second")],
            new StringWriter(), () => (80, 24), OutputMode.Interactive, () => true, showRoster: true);
        display.Start(Help);
        display.SelectAgent("second");

        for (var index = 0; index < 20; index++)
            display.AppendLine("first", $"first-{index}");

        Assert.Equal(0, display.ChatLinesFolded);
        display.SelectAgent("first");
        Assert.Equal(20, display.ChatLinesFolded);
        Assert.Contains(display.LastFrame, row => row.Contains("first-19"));
    }

    [Fact]
    public void ChatFollowAndScrollPositionBelongToEachPane()
    {
        using var display = new Display(
            [new AgentDescriptor("first", 1, "first"), new AgentDescriptor("second", 2, "second")],
            new StringWriter(), () => (80, 24), OutputMode.Interactive, () => true, showRoster: true);
        display.Start(Help);
        for (var index = 0; index < 60; index++)
            display.AppendLine("first", $"first-{index}");
        display.Scroll(
            Sancho.Console.Input.ScrollTarget.Chat,
            Sancho.Console.Input.ScrollUnit.Page,
            ScrollDirection.Older);
        var firstOffset = display.ChatViewport.ScrollFromBottom;
        Assert.True(firstOffset > 0);

        display.SelectAgent("second");
        for (var index = 0; index < 60; index++)
            display.AppendLine("second", $"second-{index}");
        display.Scroll(
            Sancho.Console.Input.ScrollTarget.Chat,
            Sancho.Console.Input.ScrollUnit.Page,
            ScrollDirection.Older);
        var secondOffset = display.ChatViewport.ScrollFromBottom;

        display.SelectAgent("first");
        Assert.Equal(firstOffset, display.ChatViewport.ScrollFromBottom);
        display.SelectAgent("second");
        Assert.Equal(secondOffset, display.ChatViewport.ScrollFromBottom);
    }
}
