using Terminal.Gui.Input;

namespace Sancho.UI;

internal sealed record Shortcut(string Keys, string Label, params (Key Key, Action<MainWindow>? Run)[] Actions);
