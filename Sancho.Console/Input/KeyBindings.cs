namespace Sancho.Console.Input;

/// <summary>
/// Translates one raw console key into exactly one <see cref="InputCommand"/>.
/// Pure: no state and no I/O, so the binding rules are tested directly.
/// </summary>
public static class KeyBindings
{
    /// <summary>
    /// Maps one key to its command; unbound keys become
    /// <see cref="InputCommand.Ignore"/>.
    /// </summary>
    public static InputCommand Map(ConsoleKeyInfo key)
    {
        // Ctrl+C is any combination with Control held, not Control alone.
        if (key.Key == ConsoleKey.C && (key.Modifiers & ConsoleModifiers.Control) != 0)
            return new InputCommand.InterruptOrQuit();

        // F2 toggles mute regardless of modifiers.
        if (key.Key == ConsoleKey.F2)
            return new InputCommand.ToggleMute();

        // Chat scrolls on the plain arrows; Shift moves the same keys to the
        // queue. Terminals commonly translate the wheel to Up/Down while the
        // alternate screen is active, so the wheel scrolls chat too.
        var shifted = (key.Modifiers & ConsoleModifiers.Shift) != 0;
        var target = shifted ? ScrollTarget.Queue : ScrollTarget.Chat;
        if (key.Key == ConsoleKey.UpArrow)
            return new InputCommand.Scroll(target, ScrollUnit.Line, ScrollDirection.Older);
        if (key.Key == ConsoleKey.DownArrow)
            return new InputCommand.Scroll(target, ScrollUnit.Line, ScrollDirection.Newer);
        if (key.Key == ConsoleKey.PageUp)
            return new InputCommand.Scroll(target, ScrollUnit.Page, ScrollDirection.Older);
        if (key.Key == ConsoleKey.PageDown)
            return new InputCommand.Scroll(target, ScrollUnit.Page, ScrollDirection.Newer);

        return new InputCommand.Ignore();
    }
}
