namespace Sancho.Console.Agents;

public abstract class AgentService
{
    public abstract bool ContinueSession { get; }

    public enum ResumeClassification
    {
        Unknown,
        Root,
        Subagent
    }

    public sealed record SessionSummary(
        string Id,
        DateTime LastActivity,
        string? Title,
        string Preview,
        ResumeClassification Resume = ResumeClassification.Unknown,
        string? ParentThreadId = null,
        string? SubagentName = null);


    public virtual string? ActiveSessionId => null;


    public abstract IAsyncEnumerable<AgentEvent> RunAsync(CancellationToken ct = default);


    public abstract void Send(string sentence);


    public abstract bool Interrupt();


    public abstract IReadOnlyList<SessionSummary> ListSessions(string targetDirectory);


    public abstract IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages();


    public abstract void VerifyAvailable();
}