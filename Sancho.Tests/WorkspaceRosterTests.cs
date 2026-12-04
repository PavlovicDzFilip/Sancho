using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The roster is a pure lookup: join order, lookups by agent and stream id,
/// and the first-healthy fallback. Selection is never stored here.
/// </summary>
public class WorkspaceRosterTests
{
    private static (Display Display, AgentWorkspace[] Workspaces) Build(params string[] ids)
    {
        var descriptors = ids
            .Select((id, index) => new AgentDescriptor(id, index + 1, id))
            .ToArray();
        var display = new Display(descriptors, new StringWriter(), () => (80, 24), OutputMode.Plain, () => false);
        var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
        var workspaces = descriptors
            .Select((descriptor, index) => OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse([]), null, display, new AudioLevelMonitor(), null, factory,
                id: descriptor.Id, number: index + 1, displayName: descriptor.DisplayName))
            .ToArray();
        return (display, workspaces);
    }

    [Fact]
    public void PreservesJoinOrderAndLookupsByIdAndStreamId()
    {
        var (_, workspaces) = Build("api", "web");
        var roster = new WorkspaceRoster(workspaces);

        Assert.Equal(new[] { "api", "web" }, roster.All.Select(workspace => workspace.Id));
        Assert.Same(workspaces[0], roster.ById("api"));
        Assert.Same(workspaces[1], roster.ById("web"));
        Assert.Null(roster.ById("missing"));
        Assert.Same(workspaces[1], roster.ByStreamId("web"));
        Assert.Null(roster.ByStreamId("missing"));
    }

    [Fact]
    public void FirstHealthySkipsFailedEntriesAndFallsBackToTheFirst()
    {
        var (_, workspaces) = Build("api", "web");
        var roster = new WorkspaceRoster(workspaces);
        Assert.Same(workspaces[0], roster.FirstHealthy);

        workspaces[0].Fail("stopped");
        Assert.Same(workspaces[1], roster.FirstHealthy);

        workspaces[1].Fail("stopped too");
        Assert.Same(workspaces[0], roster.FirstHealthy);
    }

    [Fact]
    public void DuplicateIdsAreRejected()
    {
        var (_, workspaces) = Build("api", "web");
        var duplicate = workspaces[0];

        Assert.Throws<ArgumentException>(() => new WorkspaceRoster([duplicate, duplicate]));
    }

    [Fact]
    public void EmptyRosterIsRejected()
    {
        Assert.Throws<ArgumentException>(() => new WorkspaceRoster([]));
    }
}
