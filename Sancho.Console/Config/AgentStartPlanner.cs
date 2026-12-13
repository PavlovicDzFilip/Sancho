namespace Sancho.Console.Config;

internal abstract record AgentStartPlan
{
    public sealed record Started(string Backend) : AgentStartPlan;

    public sealed record NotStarted(string Failure) : AgentStartPlan;
}

internal static class AgentStartPlanner
{
    internal static AgentStartPlan Plan(
        AgentRosterEntry entry,
        string? globalBackend,
        bool rosterRun,
        bool directoryExists,
        Func<string, bool>? isAvailable = null)
    {
        if (!directoryExists)
            return new AgentStartPlan.NotStarted(
                $"Directory '{entry.Directory}' does not exist.");

        var backend = entry.Backend ?? globalBackend;
        if (backend is null)
            return new AgentStartPlan.NotStarted("Assistant unavailable — no backend resolved.");


        if (rosterRun && isAvailable is not null && !isAvailable(backend))
            return new AgentStartPlan.NotStarted(
                $"Assistant unavailable — '{backend}' is not installed or not logged in.");

        return new AgentStartPlan.Started(backend);
    }
}