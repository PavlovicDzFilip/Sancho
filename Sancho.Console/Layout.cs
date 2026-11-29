namespace Sancho.Console;

/// <summary>A rectangle on the terminal grid, columns and rows both zero-based.</summary>
public readonly record struct Rect(int Left, int Top, int Width, int Height);

/// <summary>
/// The pane geometry for one terminal size. A closed union of
/// <see cref="PaneLayout"/> (the workspace fits) and <see cref="TooSmall"/>
/// (the terminal cannot hold the fixed split). Pure: computed from the width,
/// height and legend line count only, so it is testable without a terminal.
/// </summary>
public abstract record Layout
{
    /// <summary>The minimum terminal that can show the fixed 1/4–3/4 split.</summary>
    public const int MinimumWidth = 80;
    public const int MinimumHeight = 24;

    /// <summary>Rows reserved below the chat pane: meters, status, rule, queue, input.</summary>
    private const int ReservedRows = 8;
    private const int QueueRows = 4;

    public static Layout Compute(int width, int height, int legendLineCount)
    {
        if (width < MinimumWidth
            || height < MinimumHeight
            || legendLineCount >= height)
        {
            return new TooSmall(width, height);
        }

        var sidebarWidth = width / 4;
        var mainLeft = sidebarWidth + 1; // the divider owns column sidebarWidth
        var mainWidth = width - mainLeft;
        var chatHeight = height - ReservedRows;
        var metersTop = chatHeight;
        var statusTop = metersTop + 1;
        var separatorTop = statusTop + 1;
        var queueTop = separatorTop + 1;
        var inputTop = height - 1;
        var legendTop = height - legendLineCount;

        return new PaneLayout(
            Sidebar: new Rect(0, 0, sidebarWidth, height),
            Divider: new Rect(sidebarWidth, 0, 1, height),
            Chat: new Rect(mainLeft, 0, mainWidth, chatHeight),
            Meters: new Rect(mainLeft, metersTop, mainWidth, 1),
            Status: new Rect(mainLeft, statusTop, mainWidth, 1),
            Separator: new Rect(mainLeft, separatorTop, mainWidth, 1),
            Queue: new Rect(mainLeft, queueTop, mainWidth, QueueRows),
            Input: new Rect(mainLeft, inputTop, mainWidth, 1),
            Legend: new Rect(0, legendTop, sidebarWidth, legendLineCount),
            Width: width,
            Height: height);
    }
}

/// <summary>Every pane fits: the full workspace is drawn.</summary>
public sealed record PaneLayout(
    Rect Sidebar,
    Rect Divider,
    Rect Chat,
    Rect Meters,
    Rect Status,
    Rect Separator,
    Rect Queue,
    Rect Input,
    Rect Legend,
    int Width,
    int Height) : Layout;

/// <summary>The terminal is below the fixed-split minimum; show the resize notice.</summary>
public sealed record TooSmall(int Width, int Height) : Layout;
