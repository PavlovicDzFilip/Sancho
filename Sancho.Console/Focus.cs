namespace Sancho.Console;

using System.Diagnostics;

/// <summary>The three panes Tab can move focus between.</summary>
public enum FocusPane
{
    Sidebar,
    Chat,
    Input,
}

/// <summary>
/// The single owner of the focused pane. Tab cycles Sidebar → Chat → Input and
/// starts on the input row; F2 (typed input) and F7 (instance selection) extend
/// the focusable panes here rather than in <see cref="Display"/>.
/// </summary>
public sealed class Focus
{
    public FocusPane Current { get; private set; } = FocusPane.Input;

    public FocusPane Cycle()
    {
        Current = Current switch
        {
            FocusPane.Sidebar => FocusPane.Chat,
            FocusPane.Chat => FocusPane.Input,
            FocusPane.Input => FocusPane.Sidebar,
            // Sancho.Console treats CS8524 as an error, which fires for unnamed
            // enum values even when every named case is covered; EveryFocusPaneIsCycled
            // is the pin that fails when a pane is added.
            _ => throw new UnreachableException($"Unhandled focus pane: {Current}"),
        };
        return Current;
    }
}
