namespace Sancho.Console.LocalCommands;

public abstract record LocalCommandResult
{
    public sealed record Completed(int ExitCode) : LocalCommandResult;


    public sealed record FailedToStart(string Message) : LocalCommandResult;


    public sealed record Cancelled : LocalCommandResult;
}

public interface ILocalCommandRunner
{
    Task<LocalCommandResult> RunAsync(
        string command,
        string workingDirectory,
        Action<string> onOutputLine,
        CancellationToken ct);
}