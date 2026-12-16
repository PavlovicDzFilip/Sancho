using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sancho.UI;

internal sealed class HelpPanel : FrameView
{
    public static IReadOnlyList<string> Lines { get; } = BuildLines();

    public HelpPanel()
    {
        Title = "Help";
        CanFocus = false;
        TextFormatter.WordWrap = false;
        TextFormatter.MultiLine = true;
        Height = Dim.Auto(DimAutoStyle.Text);
        Text = string.Join('\n', Lines);
    }

    private static IReadOnlyList<string> BuildLines()
    {
        var keyWidth = Shortcuts.All.Max(shortcut => shortcut.Keys.Length);
        var lines = Shortcuts.All.Select(shortcut => FormatRow(shortcut.Keys, shortcut.Label, keyWidth)).ToList();
        lines.Add(FormatRow("!command", "Run a shell command", keyWidth));
        return lines;
    }

    private static string FormatRow(string keys, string label, int keyWidth) => $"{keys.PadRight(keyWidth)}  {label}";
}
