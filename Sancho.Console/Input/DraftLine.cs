namespace Sancho.Console.Input;

/// <summary>
/// Holds the single-line draft buffer typed while sancho runs. The text is
/// published with <see cref="Volatile"/> so the key-reader thread's write is
/// visible to transcription-triggered redraws on other threads.
/// </summary>
public sealed class DraftLine
{
    private string _text = "";

    /// <summary>The current draft text (empty when nothing has been typed).</summary>
    public string Text => Volatile.Read(ref _text);

    /// <summary>Appends one printable character.</summary>
    public void Append(char value) => Volatile.Write(ref _text, Volatile.Read(ref _text) + value);

    /// <summary>Removes the last character; a no-op on an empty draft.</summary>
    public void Backspace()
    {
        var text = Volatile.Read(ref _text);
        if (text.Length > 0)
            Volatile.Write(ref _text, text[..^1]);
    }

    /// <summary>Discards the draft without sending it.</summary>
    public void Clear() => Volatile.Write(ref _text, "");

    /// <summary>
    /// Trims and clears the draft for sending. Returns <c>null</c> for an empty
    /// or whitespace-only draft, so nothing is submitted.
    /// </summary>
    public string? Commit()
    {
        var text = Volatile.Read(ref _text);
        Volatile.Write(ref _text, "");
        var trimmed = text.Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}
