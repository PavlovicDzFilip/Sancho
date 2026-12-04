namespace Sancho.Console.Config;

/// <summary>
/// The startup decision for one roster/implicit endpoint: start a backend,
/// start as a notes writer, or become an errored row with one message.
/// </summary>
internal abstract record AgentStartPlan
{
    public sealed record Started(string Backend) : AgentStartPlan;

    public sealed record Notes : AgentStartPlan;

    public sealed record NotStarted(string Failure) : AgentStartPlan;
}

/// <summary>
/// One place deciding whether an entry starts, becomes a notes writer, or
/// becomes an errored row. Availability and the directory probe are injected
/// so the decision is testable without spawning a backend CLI or touching
/// disk.
/// </summary>
internal static class AgentStartPlanner
{
    internal static AgentStartPlan Plan(
        AgentRosterEntry entry,
        string? globalBackend,
        bool rosterRun,
        bool directoryExists,
        Func<string, bool>? isAvailable = null)
    {
        // A directory missing on restore is an errored row, not exit 2.
        if (!directoryExists)
            return new AgentStartPlan.NotStarted(
                $"Directory '{entry.Directory}' does not exist.");

        if (entry.Notes)
            return new AgentStartPlan.Notes();

        var backend = entry.Backend ?? globalBackend;
        if (backend is null)
            return new AgentStartPlan.NotStarted("Assistant unavailable — no backend resolved.");

        // The no-roster path keeps today's VerifyAvailable exit-2 contract, so
        // only a roster pre-checks availability for an errored row.
        if (rosterRun && isAvailable is not null && !isAvailable(backend))
            return new AgentStartPlan.NotStarted(
                $"Assistant unavailable — '{backend}' is not installed or not logged in.");

        return new AgentStartPlan.Started(backend);
    }
}
