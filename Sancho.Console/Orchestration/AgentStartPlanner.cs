using Sancho.Console.Config;

namespace Sancho.Console.Orchestration;

/// <summary>Whether one planned entry can start, and why not when it cannot.</summary>
internal enum AgentStartDecision
{
    Start,
    Notes,
    MissingDirectory,
    NoBackend,
    Unavailable,
}

/// <summary>The startup decision for one roster/implicit endpoint.</summary>
internal readonly record struct AgentStartPlan(
    AgentStartDecision Decision,
    string? Backend,
    string? Failure);

/// <summary>
/// One place deciding whether an entry starts, becomes a notes writer, or
/// becomes an errored row. Availability is injected so the decision is
/// testable without spawning a backend CLI.
/// </summary>
internal static class AgentStartPlanner
{
    internal static AgentStartPlan Plan(
        AgentRosterEntry entry,
        string? globalBackend,
        bool rosterRun,
        Func<string, bool>? isAvailable = null)
    {
        // A directory missing on restore is an errored row, not exit 2.
        if (!Directory.Exists(entry.Directory))
            return new AgentStartPlan(
                AgentStartDecision.MissingDirectory, null,
                $"Directory '{entry.Directory}' does not exist.");

        if (entry.Notes)
            return new AgentStartPlan(AgentStartDecision.Notes, null, null);

        var backend = entry.Backend ?? globalBackend;
        if (backend is null)
            return new AgentStartPlan(
                AgentStartDecision.NoBackend, null, "Assistant unavailable — no backend resolved.");

        // The no-roster path keeps today's VerifyAvailable exit-2 contract, so
        // only a roster pre-checks availability for an errored row.
        if (rosterRun && isAvailable is not null && !isAvailable(backend))
            return new AgentStartPlan(
                AgentStartDecision.Unavailable, backend,
                $"Assistant unavailable — '{backend}' is not installed or not logged in.");

        return new AgentStartPlan(AgentStartDecision.Start, backend, null);
    }
}
