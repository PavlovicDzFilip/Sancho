using Sancho.Console.Cli;

namespace Sancho.Console;

/// <summary>
/// Composes the left panel's short logical lines: the controls this run
/// actually supports and the flags it was started with. No rendering.
/// </summary>
internal static class WorkspaceHelp
{
    /// <summary>
    /// Always returns at least one line so the sidebar is never an empty
    /// bordered body. Interactive controls appear only when the key reader is
    /// available; a redirected-stdin run gets flags only.
    /// </summary>
    internal static IReadOnlyList<string> Compose(CliArgs args, bool keyboardAvailable)
    {
        var lines = new List<string> { "Sancho" };

        if (keyboardAvailable)
        {
            // Keep every line within the 24-row sidebar when all flags are set;
            // WorkspaceViewTests.HelpFitsTheSidebarAtMinimumSize enforces it, so
            // the lists render without section headers.
            lines.Add("Ctrl+C: interrupt/quit");
            lines.Add("F2: mute mic");
            if (args.Meeting)
                lines.Add("F3: mute Others");
            lines.Add("Arrows, PgUp/PgDn: chat");
            lines.Add("Shift+Arrows/PgUp/PgDn: queue");
            lines.Add("Type: message");
            lines.Add("Enter: send");
            lines.Add("Esc: clear");
            lines.Add("!cmd: run locally");
            lines.Add("/cmd: agent command");
        }
        else
        {
            lines.Add("No interactive controls (input is redirected)");
        }

        var flags = new List<string>();
        if (args.Notes)
            flags.Add("--notes");
        if (args.Meeting)
            flags.Add("--meeting");
        if (args.Continue)
            flags.Add("--continue");
        if (args.Agent is not null)
            flags.Add($"--agent {args.Agent}");
        if (args.Model is not null)
            flags.Add($"--model {args.Model}");
        if (args.DirectoryPath is not null)
            flags.Add($"--dir {args.DirectoryPath}");
        if (args.AgentArguments.Length > 0)
            flags.Add("-- ...");

        if (flags.Count > 0)
            lines.AddRange(flags);

        return lines;
    }
}
