namespace Sancho.Console.Input;

/// <summary>What one keystroke did to the draft.</summary>
public enum TypedKeyOutcome
{
    /// <summary>The key is not part of typed input (arrows, F-keys, control chars).</summary>
    Ignored,

    /// <summary>The draft changed and should be repainted.</summary>
    Edited,

    /// <summary>Enter committed a non-empty draft; the text is in <c>committed</c>.</summary>
    Committed,

    /// <summary>Ctrl+C was pressed; sancho should stop without sending the draft.</summary>
    Quit,
}

/// <summary>
/// Maps one <see cref="ConsoleKeyInfo"/> to one draft action. Pure and
/// TTY-free so the editing, commit and cancel rules are unit-testable.
/// </summary>
public sealed class TypedInputController
{
    private readonly DraftLine _draft = new();

    /// <summary>The current draft text, for rendering.</summary>
    public string Draft => _draft.Text;

    /// <summary>
    /// Applies one keystroke. <paramref name="committed"/> receives the trimmed
    /// text when the outcome is <see cref="TypedKeyOutcome.Committed"/>, and is
    /// <c>null</c> otherwise.
    /// </summary>
    public TypedKeyOutcome Feed(ConsoleKeyInfo key, out string? committed)
    {
        committed = null;

        if (key.Key == ConsoleKey.C && (key.Modifiers & ConsoleModifiers.Control) != 0)
            return TypedKeyOutcome.Quit;

        // Enter, or a literal newline from a paste, commits the current line.
        if (key.Key == ConsoleKey.Enter || key.KeyChar is '\r' or '\n')
        {
            committed = _draft.Commit();
            return committed is null ? TypedKeyOutcome.Edited : TypedKeyOutcome.Committed;
        }

        if (key.Key == ConsoleKey.Escape)
        {
            _draft.Clear();
            return TypedKeyOutcome.Edited;
        }

        if (key.Key == ConsoleKey.Backspace)
        {
            _draft.Backspace();
            return TypedKeyOutcome.Edited;
        }

        // Everything printable is appended; control characters and '\0'
        // (arrows, Home/End/Delete, F-keys, Tab, Ctrl/Alt combinations) are ignored.
        if (!char.IsControl(key.KeyChar) && key.KeyChar != '\0')
        {
            _draft.Append(key.KeyChar);
            return TypedKeyOutcome.Edited;
        }

        return TypedKeyOutcome.Ignored;
    }
}
