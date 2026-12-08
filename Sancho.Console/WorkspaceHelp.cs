namespace Sancho.Console;

/// <summary>Composes the workspace's interactive control hints.</summary>
internal static class WorkspaceHelp
{
    internal static IReadOnlyList<string> Compose(bool keyboardAvailable)
    {
        var lines = new List<string> { "Sancho" };
        if (keyboardAvailable)
        {
            lines.Add("Ctrl+C: interrupt/quit");
            lines.Add("F2: mute mic");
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

        return lines;
    }
}
