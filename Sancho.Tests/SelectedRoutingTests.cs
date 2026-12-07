using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Typed input targets the selected agent only: a local command runs in that
/// agent's directory and renders in its chat, and a typed '/' reaches only
/// that agent's backend.
/// </summary>
public class SelectedRoutingTests
{
    [Fact]
    public async Task LocalCommandRunsInTheSelectedDirectoryAndRendersOnlyThere()
    {
        var root = Path.Combine(Path.GetTempPath(), "sancho-routing-" + Guid.NewGuid());
        try
        {
            var runner = new FakeLocalCommandRunner { Lines = ["ok"] };
            var (display, orchestrator, _, _) = Create(runner, root);
            display.SelectAgent("two");
            using var lifetime = new CancellationTokenSource();
            var lane = orchestrator.ConsumeLocalCommandsAsync(lifetime.Token);

            Type(orchestrator, "!pwd");
            Assert.True(orchestrator.HandleCommand(new InputCommand.CommitDraft()));
            await WaitUntilAsync(() => runner.Command is not null);

            Assert.Equal("two", display.SelectedAgentId);
            Assert.Equal(Path.Combine(root, "two"), runner.WorkingDirectory);
            Assert.Contains("!pwd", OrchestratorTestSeams.History(display));

            display.SelectAgent("one");
            Assert.DoesNotContain("!pwd", OrchestratorTestSeams.History(display));

            await lifetime.CancelAsync();
            await lane;
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    [Fact]
    public void TypedAgentCommandReachesOnlyTheSelectedBackend()
    {
        var root = Path.Combine(Path.GetTempPath(), "sancho-routing-" + Guid.NewGuid());
        try
        {
            var (display, orchestrator, one, two) = Create(new FakeLocalCommandRunner(), root);
            display.SelectAgent("two");

            Type(orchestrator, "/review");
            Assert.True(orchestrator.HandleCommand(new InputCommand.CommitDraft()));
            orchestrator.InputQueue.MarkReady();
            orchestrator.TryFlushBuffer();

            Assert.Equal(new[] { "/review" }, two.Sent);
            Assert.Empty(one.Sent);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, true);
        }
    }

    private static (Display Display, Orchestrator Orchestrator, RecordingAgent One, RecordingAgent Two)
        Create(FakeLocalCommandRunner runner, string root)
    {
        Directory.CreateDirectory(Path.Combine(root, "one"));
        Directory.CreateDirectory(Path.Combine(root, "two"));
        var descriptors = new[]
        {
            new AgentDescriptor("one", 1, "one"),
            new AgentDescriptor("two", 2, "two"),
        };
        var display = new Display(
            descriptors, new StringWriter(), () => (80, 24), OutputMode.Plain, () => false,
            showRoster: true);
        var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
        var one = new RecordingAgent();
        var two = new RecordingAgent();
        var first = OrchestratorTestSeams.CreateWorkspace(
            CliArgs.Parse([]), one, display, new AudioLevelMonitor(), runner, factory,
            directory: Path.Combine(root, "one"),
            id: "one", number: 1, displayName: "one");
        var second = OrchestratorTestSeams.CreateWorkspace(
            CliArgs.Parse([]), two, display, new AudioLevelMonitor(), runner, factory,
            directory: Path.Combine(root, "two"),
            id: "two", number: 2, displayName: "two");
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), [first, second], display, new AudioLevelMonitor(),
            NullLogger<Orchestrator>.Instance);
        display.SelectAgent("one");
        return (display, orchestrator, one, two);
    }

    private static void Type(Orchestrator orchestrator, string text)
    {
        foreach (var character in text)
            orchestrator.HandleCommand(new InputCommand.InsertCharacter(character));
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(5);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new Xunit.Sdk.XunitException("Condition was not met within 5 seconds.");
            await Task.Delay(10);
        }
    }
}
