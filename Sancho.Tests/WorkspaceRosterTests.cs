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
    public void TwoWorkspacesSharingADirectoryRemainDistinctById()
    {
        var shared = Path.Combine(Path.GetTempPath(), "sancho-shared-" + Guid.NewGuid());
        Directory.CreateDirectory(shared);
        try
        {
            var descriptors = new[]
            {
                new AgentDescriptor("one", 1, "one"),
                new AgentDescriptor("two", 2, "two"),
            };
            var display = new Display(
                descriptors, new StringWriter(), () => (80, 24), OutputMode.Plain, () => false);
            var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
            var one = OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse([]), null, display, new AudioLevelMonitor(), null, factory,
                directory: shared, id: "one", number: 1, displayName: "one", thread: "s1");
            var two = OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse([]), null, display, new AudioLevelMonitor(), null, factory,
                directory: shared, id: "two", number: 2, displayName: "two", thread: null);
            var roster = new WorkspaceRoster([one, two]);

            Assert.Equal(shared, one.Directory);
            Assert.Equal(shared, two.Directory);
            Assert.Equal("s1", one.Thread);
            Assert.Null(two.Thread);
            Assert.Same(one, roster.ById("one"));
            Assert.Same(two, roster.ById("two"));
            Assert.Equal(2, roster.All.Count);
        }
        finally
        {
            Directory.Delete(shared, true);
        }
    }

    [Fact]
    public void DuplicateIdsAreRejected()
    {
        var (_, workspaces) = Build("api", "web");
        var duplicate = workspaces[0];

        Assert.Throws<ArgumentException>(() => new WorkspaceRoster([duplicate, duplicate]));
    }

    [Fact]
    public void EmptyRosterIsSupportedUntilAnAgentIsAdded()
    {
        var (_, workspaces) = Build("api");
        var roster = new WorkspaceRoster([]);

        Assert.Empty(roster.All);
        Assert.Null(roster.First);
        Assert.Null(roster.FirstHealthy);

        roster.Add(workspaces[0]);

        Assert.Same(workspaces[0], roster.First);
        Assert.Same(workspaces[0], roster.ById("api"));
        Assert.Same(workspaces[0], roster.ByStreamId("api"));
    }
}
