namespace Sancho.Shell;

// ExitCode is null when the Shell command was stopped before it exited.
internal sealed record ShellCommandResult(string Output, int LinesCut, int? ExitCode);
