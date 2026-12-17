using Sancho.History;
using Terminal.Gui.Drawing;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Sancho.UI;

// The colour of each kind of History line, shared by the History and Queue panels.
internal static class HistoryColors
{
    public static Attribute For(HistoryLineStyle style, Attribute normal) => style switch
    {
        HistoryLineStyle.Dim => new Attribute(new Color(ColorName16.DarkGray), normal.Background),
        HistoryLineStyle.Error => new Attribute(new Color(ColorName16.Red), normal.Background),
        HistoryLineStyle.Me => new Attribute(new Color(ColorName16.Cyan), normal.Background),
        HistoryLineStyle.Others => new Attribute(new Color(ColorName16.Magenta), normal.Background),
        HistoryLineStyle.Agent => new Attribute(new Color(StandardColor.Orange), normal.Background),
        _ => normal,
    };
}
