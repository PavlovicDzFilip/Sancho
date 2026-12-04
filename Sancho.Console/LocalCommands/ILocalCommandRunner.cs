namespace Sancho.Console.LocalCommands;

/// <summary>
/// The outcome of one local command. A closed union: every case carries only
/// the data that is meaningful for it, so there is no nullable exit code or
/// error string whose validity depends on an out-of-band flag.
/// </summary>
public abstract record LocalCommandResult
{
    /// <summary>The shell started and exited; <paramref name="ExitCode"/> is real.</summary>
    public sealed record Completed(int ExitCode) : LocalCommandResult;

    /// <summary>The shell could not be started; nothing ran.</summary>
    public sealed record FailedToStart(string Message) : LocalCommandResult;

    /// <summary>Sancho shut down while the command was running; the tree was killed.</summary>
    public sealed record Cancelled : LocalCommandResult;
}

/// <summary>
/// The seam for running one command in the platform shell. The real adapter
/// (<see cref="ShellCommandRunner"/>) is the only OS-specific code; tests use a
/// fake so they never start a host shell.
/// </summary>
public interface ILocalCommandRunner
{
    /// <summary>
    /// Runs <paramref name="command"/> in <paramref name="workingDirectory"/>,
    /// calling <paramref name="onOutputLine"/> for each merged stdout/stderr line
    /// in arrival order. It never throws for a start failure or cancellation;
    /// those are returned as <see cref="LocalCommandResult"/> cases.
    /// </summary>
    Task<LocalCommandResult> RunAsync(
        string command,
        string workingDirectory,
        Action<string> onOutputLine,
        CancellationToken ct);
}
