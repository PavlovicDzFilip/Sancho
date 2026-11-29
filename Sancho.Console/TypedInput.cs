namespace Sancho.Console;

/// <summary>The kinds of key the input box can own.</summary>
public enum TypedKeyKind
{
    /// <summary>A printable character to append to the draft.</summary>
    Insert,

    /// <summary>Remove the last character.</summary>
    Backspace,

    /// <summary>Deliver the trimmed draft as one utterance.</summary>
    Submit,

    /// <summary>Clear a non-empty draft without sending it.</summary>
    Cancel,

    /// <summary>Not one of the input box's keys; leave it to its owner.</summary>
    Ignored,
}

/// <summary>
/// Classifies one console key for the input box: a printable character,
/// Backspace, Enter, Esc, or a key the box does not own. Pure: it never reads
/// the console or touches the draft, so the classification is pinned by tests
/// without a TTY. The caller uses <see cref="ConsoleKeyInfo.KeyChar"/> for an
/// <see cref="TypedKeyKind.Insert"/> result; there is no payload to mis-set.
/// </summary>
public static class TypedInput
{
    public static TypedKeyKind Classify(ConsoleKeyInfo key)
    {
        // A control/alt combination belongs to a feature key (Ctrl+C already
        // ran before this), never to the text box. Shift is allowed: it is
        // how uppercase and symbols arrive.
        if ((key.Modifiers & (ConsoleModifiers.Control | ConsoleModifiers.Alt)) != 0)
            return TypedKeyKind.Ignored;

        if (key.Key == ConsoleKey.Enter || key.KeyChar is '\r' or '\n')
            return TypedKeyKind.Submit;

        if (key.Key == ConsoleKey.Backspace)
            return TypedKeyKind.Backspace;

        if (key.Key == ConsoleKey.Escape)
            return TypedKeyKind.Cancel;

        // Tab cycles focus and is dispatched before typed input; never consume it.
        if (key.Key == ConsoleKey.Tab)
            return TypedKeyKind.Ignored;

        if (!char.IsControl(key.KeyChar) && key.KeyChar != '\0')
            return TypedKeyKind.Insert;

        // Arrows, Home/End/Delete, function keys and other control characters
        // stay with the features that own them.
        return TypedKeyKind.Ignored;
    }
}
