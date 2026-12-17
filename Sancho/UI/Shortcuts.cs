using System.Diagnostics.CodeAnalysis;
using Terminal.Gui.Input;

namespace Sancho.UI;

internal static class Shortcuts
{
    public static IReadOnlyList<Shortcut> All { get; } =
    [
        new("F2", "Mute/unmute Me", (Key.F2, window => window.ToggleMe())),
        new("F3", "Mute/unmute Others", (Key.F3, window => window.ToggleOthers())),
        new("F4", "Audio devices", (Key.F4, window => window.ChooseDevices())),
        new("Ctrl+N", "New agent", (Key.N.WithCtrl, window => window.CreateAgent())),
        new("Ctrl+R", "Rename agent", (Key.R.WithCtrl, window => window.RenameAgent())),
        new("Ctrl+Delete", "Delete agent", (Key.Delete.WithCtrl, window => window.DeleteAgent())),
        new("Ctrl+↑/↓", "Previous/next agent", (Key.CursorUp.WithCtrl, window => window.SelectPreviousAgent()), (Key.CursorDown.WithCtrl, window => window.SelectNextAgent())),
        new("PgUp/PgDn", "Scroll history", (Key.PageUp, window => window.ScrollHistoryUp()), (Key.PageDown, window => window.ScrollHistoryDown())),
        new("Ctrl+End", "Jump to newest", (Key.End.WithCtrl, window => window.JumpToNewestHistory())),
        new("Ctrl+L", "Clear queue", (Key.L.WithCtrl, window => window.ClearQueue())),
        new("Enter", "Send", (Key.Enter, window => window.Send())),
        new("Esc", "Clear line / stop", (Key.Esc, window => window.ClearLineOrStop())),
        new("Ctrl+C", "Stop (twice: quit)", (Key.C.WithCtrl, window => window.StopOrQuit())),
        new("Ctrl+Q", "Quit", (Key.Q.WithCtrl, window => window.Quit())),
    ];

    public static bool TryFind(Key key, [NotNullWhen(true)] out Action<MainWindow>? run)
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
