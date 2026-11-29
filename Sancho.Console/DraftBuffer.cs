using System.Text;

namespace Sancho.Console;

/// <summary>
/// The single-line draft for the input box: append, Backspace, clear and the
/// trim-for-commit rule. Pure and dependency-free, so the editing and commit
/// rules are unit-testable without a terminal. The display owns exactly one of
/// these and reads it as the one source of the draft.
/// </summary>
public sealed class DraftBuffer
{
    private readonly StringBuilder _text = new();

    /// <summary>The current draft, untrimmed.</summary>
    public string Text => _text.ToString();

    /// <summary>Replaces the whole draft (the F5 <c>SetDraft</c> seam).</summary>
    public void Set(string? text)
    {
        _text.Clear();
        if (!string.IsNullOrEmpty(text))
            _text.Append(text);
    }

    /// <summary>Appends one printable character.</summary>
    public void Append(char character) => _text.Append(character);

    /// <summary>Removes the last character; a no-op on an empty draft.</summary>
    public void Backspace()
    {
        if (_text.Length > 0)
            _text.Length--;
    }

    /// <summary>Empties the draft.</summary>
    public void Clear() => _text.Clear();

    /// <summary>
    /// The text a commit would deliver: the draft trimmed, or <c>null</c> when
    /// it holds nothing but whitespace or is empty. Punctuation is kept.
    /// </summary>
    public string? PendingText()
    {
        var trimmed = _text.ToString().Trim();
        return trimmed.Length == 0 ? null : trimmed;
    }
}
