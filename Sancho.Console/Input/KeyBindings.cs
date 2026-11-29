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

        return new InputCommand.Ignore();
    }
}
