using Sancho.History;
using Terminal.Gui.Drawing;
using Terminal.Gui.Text;
using Terminal.Gui.ViewBase;

namespace Sancho.UI;

// The status line under the History: coloured parts, drawn left to right on one row.
internal sealed class StatusLine : View
{
    private IReadOnlyList<(string Text, HistoryLineStyle Style)> _parts = [];

    internal void Show(IReadOnlyList<(string Text, HistoryLineStyle Style)> parts)
    {
        if (_parts.SequenceEqual(parts))
        {
            return;
        }

        _parts = [.. parts];
        SetNeedsDraw();
    }

    // Eight cells on a 60 dB scale: none lit at -60 dB and below, all lit at 0 dB and above.
    internal static string Meter(float level)
    {
        var lit = level <= 0 ? 0 : Math.Clamp((int)Math.Round((20 * Math.Log10(level) + 60) / 60 * 8), 0, 8);
        return new string('█', lit) + new string('░', 8 - lit);
    }

    protected override bool OnDrawingContent(DrawContext? context)
    {
        var normal = GetAttributeForRole(VisualRole.Normal);
        var x = 0;
        foreach (var (text, style) in _parts)
        {
            SetAttribute(HistoryColors.For(style, normal));
            Move(x, 0);
            AddStr(text);
            x += text.GetColumns();
        }

        return true;
    }
}
