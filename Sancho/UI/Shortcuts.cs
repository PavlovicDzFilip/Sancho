using Terminal.Gui.Input;

namespace Sancho.UI;

internal static class Shortcuts
{
    // A null action means the Shortcut's feature comes in a later ticket, so the key does nothing yet.
    public static IReadOnlyList<Shortcut> All { get; } =
    [
        new("F2", "Mute/unmute Me", (Key.F2, null)),
        new("F3", "Mute/unmute Others", (Key.F3, null)),
        new("F4", "Audio devices", (Key.F4, null)),
        new("Ctrl+N", "New agent", (Key.N.WithCtrl, window => window.CreateAgent())),
        new("Ctrl+R", "Rename agent", (Key.R.WithCtrl, window => window.RenameAgent())),
        new("Ctrl+Delete", "Delete agent", (Key.Delete.WithCtrl, window => window.DeleteAgent())),
        new("Ctrl+↑/↓", "Previous/next agent", (Key.CursorUp.WithCtrl, window => window.SelectPreviousAgent()), (Key.CursorDown.WithCtrl, window => window.SelectNextAgent())),
        new("PgUp/PgDn", "Scroll history", (Key.PageUp, null), (Key.PageDown, null)),
        new("Ctrl+End", "Jump to newest", (Key.End.WithCtrl, null)),
        new("Ctrl+L", "Clear queue", (Key.L.WithCtrl, null)),
        new("Enter", "Send", (Key.Enter, null)),
        new("Esc", "Clear line / stop", (Key.Esc, null)),
        new("Ctrl+C", "Stop (twice: quit)", (Key.C.WithCtrl, window => window.StopOrQuit())),
        new("Ctrl+Q", "Quit", (Key.Q.WithCtrl, window => window.Quit())),
    ];

    public static bool TryFind(Key key, out Action<MainWindow>? run)
    {
        foreach (var shortcut in All)
        {
            foreach (var action in shortcut.Actions)
            {
                if (action.Key == key)
                {
                    run = action.Run;
                    return true;
                }
            }
        }

        run = null;
        return false;
    }
}
