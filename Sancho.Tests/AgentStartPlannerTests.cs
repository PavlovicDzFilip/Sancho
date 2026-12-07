using Sancho.Console.Config;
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
        => new("api", directory ?? Directory.GetCurrentDirectory(), backend, notes, false, null, null);

    [Fact]
    public void MissingDirectoryBecomesAnErroredRow()
    {
        var missing = Path.Combine(Path.GetTempPath(), "sancho-missing-" + Guid.NewGuid());

        var plan = AgentStartPlanner.Plan(
            Entry(backend: "dummy", directory: missing),
            globalBackend: null, rosterRun: true, directoryExists: false, _ => true);

        var notStarted = Assert.IsType<AgentStartPlan.NotStarted>(plan);
        Assert.Contains(missing, notStarted.Failure);
    }

    [Fact]
    public void UnavailableKnownBackendBecomesAnErroredRow()
    {
        var plan = AgentStartPlanner.Plan(
            Entry(backend: "hermes"),
            globalBackend: null, rosterRun: true, directoryExists: true, _ => false);

        var notStarted = Assert.IsType<AgentStartPlan.NotStarted>(plan);
        Assert.Contains("hermes", notStarted.Failure);
    }

    [Fact]
    public void AvailableBackendStarts()
    {
        var plan = AgentStartPlanner.Plan(
            Entry(backend: "claude"),
            globalBackend: null, rosterRun: true, directoryExists: true, _ => true);

        Assert.Equal("claude", Assert.IsType<AgentStartPlan.Started>(plan).Backend);
    }

    [Fact]
    public void NotesEntryStartsWithoutCheckingAvailability()
    {
        var plan = AgentStartPlanner.Plan(
            Entry(backend: "claude", notes: true),
            globalBackend: null, rosterRun: true, directoryExists: true, _ => false);

        Assert.IsType<AgentStartPlan.Notes>(plan);
    }

    [Fact]
    public void MissingGlobalBackendIsReported()
    {
        var plan = AgentStartPlanner.Plan(
            Entry(), globalBackend: null, rosterRun: true, directoryExists: true, _ => true);

        Assert.IsType<AgentStartPlan.NotStarted>(plan);
    }

    [Fact]
    public void NoRosterDoesNotPrecheckAvailability()
    {
        // The no-roster path keeps VerifyAvailable, which throws to exit 2.
        var plan = AgentStartPlanner.Plan(
            Entry(backend: "hermes"),
            globalBackend: null, rosterRun: false, directoryExists: true, _ => false);

        Assert.IsType<AgentStartPlan.Started>(plan);
    }

    [Fact]
    public void PlanCasesAreExactlyTheHandledSet()
        => ClosedUnionAssertions.AssertCases<AgentStartPlan>("Notes", "NotStarted", "Started");
}
