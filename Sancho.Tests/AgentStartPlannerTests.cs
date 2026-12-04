using Sancho.Console.Config;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The startup decision Program applies per entry: missing directory and
/// unavailable known backend become errored rows, notes needs no backend, and
/// the no-roster path keeps VerifyAvailable's exit-2 contract.
/// </summary>
public class AgentStartPlannerTests
{
    private static AgentRosterEntry Entry(
        string? backend = null, bool notes = false, string? directory = null)
        => new("api", directory ?? Directory.GetCurrentDirectory(), backend, notes, false, null);

    [Fact]
    public void MissingDirectoryBecomesAnErroredRow()
    {
        var missing = Path.Combine(Path.GetTempPath(), "sancho-missing-" + Guid.NewGuid());

        var plan = AgentStartPlanner.Plan(
            Entry(backend: "dummy", directory: missing), null, rosterRun: true, _ => true);

        Assert.Equal(AgentStartDecision.MissingDirectory, plan.Decision);
        Assert.Contains(missing, plan.Failure);
    }

    [Fact]
    public void UnavailableKnownBackendBecomesAnErroredRow()
    {
        var plan = AgentStartPlanner.Plan(
            Entry(backend: "hermes"), globalBackend: null, rosterRun: true, _ => false);

        Assert.Equal(AgentStartDecision.Unavailable, plan.Decision);
        Assert.Equal("hermes", plan.Backend);
        Assert.Contains("hermes", plan.Failure);
    }

    [Fact]
    public void AvailableBackendStarts()
    {
        var plan = AgentStartPlanner.Plan(
            Entry(backend: "claude"), globalBackend: null, rosterRun: true, _ => true);

        Assert.Equal(AgentStartDecision.Start, plan.Decision);
        Assert.Equal("claude", plan.Backend);
        Assert.Null(plan.Failure);
    }

    [Fact]
    public void NotesEntryStartsWithoutCheckingAvailability()
    {
        var plan = AgentStartPlanner.Plan(
            Entry(backend: "claude", notes: true), globalBackend: null, rosterRun: true, _ => false);

        Assert.Equal(AgentStartDecision.Notes, plan.Decision);
        Assert.Null(plan.Failure);
    }

    [Fact]
    public void MissingGlobalBackendIsReported()
    {
        var plan = AgentStartPlanner.Plan(Entry(), globalBackend: null, rosterRun: true, _ => true);

        Assert.Equal(AgentStartDecision.NoBackend, plan.Decision);
        Assert.NotNull(plan.Failure);
    }

    [Fact]
    public void NoRosterDoesNotPrecheckAvailability()
    {
        // The no-roster path keeps VerifyAvailable, which throws to exit 2.
        var plan = AgentStartPlanner.Plan(
            Entry(backend: "hermes"), globalBackend: null, rosterRun: false, _ => false);

        Assert.Equal(AgentStartDecision.Start, plan.Decision);
    }
}
