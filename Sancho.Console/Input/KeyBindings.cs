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

        // F2 toggles the microphone mute and F3 the Others stream, regardless
        // of modifiers.
        if (key.Key == ConsoleKey.F2)
            return new InputCommand.ToggleMicMute();
        if (key.Key == ConsoleKey.F3)
            return new InputCommand.ToggleOthersMute();
        if (key.Key == ConsoleKey.N && (key.Modifiers & ConsoleModifiers.Control) != 0)
            return new InputCommand.OpenAgentCreationDialog();
        if (key.Key == ConsoleKey.R && (key.Modifiers & ConsoleModifiers.Control) != 0)
            return new InputCommand.OpenSessionRenameDialog();
        if (key.Key == ConsoleKey.Delete && (key.Modifiers & ConsoleModifiers.Control) != 0)
            return new InputCommand.RemoveSelectedAgent();

        // Chat scrolls on the plain arrows; Shift moves the same keys to the
        // queue. Terminals commonly translate the wheel to Up/Down while the
        // alternate screen is active, so the wheel scrolls chat too.
        var shifted = (key.Modifiers & ConsoleModifiers.Shift) != 0;
        var target = shifted ? ScrollTarget.Queue : ScrollTarget.Chat;
        if (key.Key == ConsoleKey.UpArrow)
            return new InputCommand.Scroll(target, ScrollUnit.Line, ScrollDirection.Older);
        if (key.Key == ConsoleKey.DownArrow)
            return new InputCommand.Scroll(target, ScrollUnit.Line, ScrollDirection.Newer);
        if (key.Key == ConsoleKey.Tab && (key.Modifiers & ConsoleModifiers.Shift) != 0)
            return new InputCommand.SelectNextAgent();
        if (key.Key == ConsoleKey.LeftArrow)
            return new InputCommand.NavigateBack();
        if (key.Key == ConsoleKey.RightArrow)
            return new InputCommand.NavigateForward();
        if (key.Key == ConsoleKey.PageUp)
            return new InputCommand.Scroll(target, ScrollUnit.Page, ScrollDirection.Older);
        if (key.Key == ConsoleKey.PageDown)
            return new InputCommand.Scroll(target, ScrollUnit.Page, ScrollDirection.Newer);

        // Everything still holding Control or Alt is ignored: the input row
        // never becomes a home for shortcuts, and AltGr-composed characters do
        // not type (the app is English-only).
        if ((key.Modifiers & (ConsoleModifiers.Control | ConsoleModifiers.Alt)) != 0)
            return new InputCommand.Ignore();

        // Enter, Escape and Backspace are identified by identity (with character
        // fallbacks for terminals that report only the char). Printable typing
        // uses KeyChar, never ConsoleKey, before the printable test.
        if (key.Key == ConsoleKey.Enter || key.KeyChar is '\r' or '\n')
            return new InputCommand.CommitDraft();
        if (key.Key == ConsoleKey.Escape || key.KeyChar == '\u001b')
            return new InputCommand.ClearDraft();
        if (key.Key == ConsoleKey.Backspace || key.KeyChar == '\b')
            return new InputCommand.RemoveLastCharacter();
        if (key.KeyChar != '\0' && !char.IsControl(key.KeyChar))
            return new InputCommand.InsertCharacter(key.KeyChar);

        return new InputCommand.Ignore();
    }
}
