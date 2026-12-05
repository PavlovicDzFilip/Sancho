using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The P1 selection gesture: Tab opens and closes the Agents panel, Up/Down
/// auto-selects and the right pane follows, typing is modal, and Enter/Esc
/// leave the panel without touching the draft.
/// </summary>
public class SelectionGestureTests
{
    private static (Display Display, Orchestrator Orchestrator) Create()
    {
        var descriptors = new[]
        {
            new AgentDescriptor("one", 1, "one"),
            new AgentDescriptor("two", 2, "two"),
        };
        var display = new Display(
            descriptors, new StringWriter(), () => (80, 24), OutputMode.Plain, () => false,
            showRoster: true);
        var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
        var workspaces = descriptors
            .Select((descriptor, index) => OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse([]), null, display, new AudioLevelMonitor(), null, factory,
                id: descriptor.Id, number: index + 1, displayName: descriptor.DisplayName))
            .ToArray();
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), workspaces, display, new AudioLevelMonitor(),
            NullLogger<Orchestrator>.Instance);
        display.SelectAgent("one");
        return (display, orchestrator);
    }

    private static bool Handle(Orchestrator orchestrator, InputCommand command)
        => orchestrator.HandleCommand(command);

    private static void Type(Orchestrator orchestrator, string text)
    {
        foreach (var character in text)
            Handle(orchestrator, new InputCommand.InsertCharacter(character));
    }

    [Fact]
    public void TabInANoRosterRunKeepsNormalFocusAndTypingWorks()
    {
        var display = new Display(
            new StringWriter(), () => (80, 24), OutputMode.Plain, () => false);
        var orchestrator = OrchestratorTestSeams.Create(
            null!, null!, CliArgs.Parse([]), agentService: null, display,
            new AudioLevelMonitor(), logger: NullLogger<Orchestrator>.Instance);

        Assert.True(orchestrator.HandleCommand(new InputCommand.FocusNext()));
        Assert.Equal(FocusPanel.Normal, display.Focus);

        Assert.True(orchestrator.HandleCommand(new InputCommand.InsertCharacter('x')));
        Assert.Equal("x", display.InputRow.Draft);
    }

    [Fact]
    public void TabCyclesAgentsHelpNormalAndShiftTabReverses()
    {
        var (display, orchestrator) = Create();

        Assert.True(Handle(orchestrator, new InputCommand.FocusNext()));
        Assert.Equal(FocusPanel.Agents, display.Focus);

        Assert.True(Handle(orchestrator, new InputCommand.FocusNext()));
        Assert.Equal(FocusPanel.Help, display.Focus);

        Assert.True(Handle(orchestrator, new InputCommand.FocusPrevious()));
        Assert.Equal(FocusPanel.Agents, display.Focus);

        Assert.True(Handle(orchestrator, new InputCommand.FocusPrevious()));
        Assert.Equal(FocusPanel.Normal, display.Focus);

        Assert.True(Handle(orchestrator, new InputCommand.FocusPrevious()));
        Assert.Equal(FocusPanel.Help, display.Focus);
    }

    [Fact]
    public void UpDownInAgentsAutoSelectsAndTheRightPaneFollows()
    {
        var (display, orchestrator) = Create();
        Handle(orchestrator, new InputCommand.FocusNext());
        Assert.Equal("one", display.SelectedAgentId);

        Handle(orchestrator, new InputCommand.Scroll(ScrollTarget.Chat, ScrollUnit.Line, ScrollDirection.Newer));
        Assert.Equal("two", display.SelectedAgentId);

        Handle(orchestrator, new InputCommand.Scroll(ScrollTarget.Chat, ScrollUnit.Line, ScrollDirection.Older));
        Assert.Equal("one", display.SelectedAgentId);
    }

    [Fact]
    public void TypingWhileAgentsFocusedInsertsNothing()
    {
        var (display, orchestrator) = Create();
        Handle(orchestrator, new InputCommand.FocusNext());

        Type(orchestrator, "hello");
        Handle(orchestrator, new InputCommand.RemoveLastCharacter());

        Assert.Equal("", display.InputRow.Draft);
        Assert.Equal(FocusPanel.Agents, display.Focus);
    }

    [Fact]
    public void EnterAndEscapeLeaveThePanelWithoutTouchingTheDraft()
    {
        var (display, orchestrator) = Create();

        Handle(orchestrator, new InputCommand.FocusNext());
        Assert.True(Handle(orchestrator, new InputCommand.CommitDraft()));
        Assert.Equal(FocusPanel.Normal, display.Focus);
        Assert.Equal("", display.InputRow.Draft);

        Type(orchestrator, "keep me");
        Handle(orchestrator, new InputCommand.FocusNext());
        Assert.True(Handle(orchestrator, new InputCommand.ClearDraft()));
        Assert.Equal(FocusPanel.Normal, display.Focus);
        Assert.Equal("keep me", display.InputRow.Draft);
    }
}
