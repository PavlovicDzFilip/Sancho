using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

public class SelectionGestureTests
{
    [Fact]
    public void IgnoredTabDoesNotBlockTyping()
    {
        using var display = new Display(
            new StringWriter(), () => (80, 24), OutputMode.Plain, () => false);
        var orchestrator = OrchestratorTestSeams.Create(
            null!, null!, CliArgs.Parse([]), agentService: null, display,
            new AudioLevelMonitor(), logger: NullLogger<Orchestrator>.Instance);

        Assert.True(orchestrator.HandleCommand(new InputCommand.Ignore()));
        Assert.True(orchestrator.HandleCommand(new InputCommand.InsertCharacter('x')));
        Assert.Equal("x", display.InputRow.Draft);
    }

    [Fact]
    public void CtrlNOpensPickerAndHasNoEffectWhileItIsOpen()
    {
        var descriptors = new[]
        {
            new AgentDescriptor("one", 1, "one"),
            new AgentDescriptor("two", 2, "two"),
        };
        using var display = new Display(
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

        orchestrator.HandleCommand(new InputCommand.OpenAgentCreationDialog());
        var opened = orchestrator.AgentCreationDialogForTests;

        Assert.NotNull(opened);
        orchestrator.HandleCommand(new InputCommand.OpenAgentCreationDialog());
        Assert.Same(opened, orchestrator.AgentCreationDialogForTests);
    }
}
