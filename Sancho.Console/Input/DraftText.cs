using System.Text;

namespace Sancho.Console.Input;

/// <summary>
/// The single-line text the user is composing for the input row. Pure mutable
/// state with no console or display dependency, so the append, remove, clear
/// and commit-trim rules are testable without a terminal.
/// </summary>
internal sealed class DraftText
{
    private readonly StringBuilder _text = new();

    /// <summary>The raw draft text.</summary>
    internal string Text => _text.ToString();

    /// <summary>
    /// The trimmed text to deliver, or <c>null</c> when the draft is empty or
    /// whitespace-only, so a blank commit never reaches delivery.
    /// </summary>
    internal string? PendingText
    {
        get
        {
            var trimmed = _text.ToString().Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }
    }

    /// <summary>Appends one typed character.</summary>
    internal void Append(char character) => _text.Append(character);

    /// <summary>Removes the last character; a no-op when the draft is empty.</summary>
    internal void RemoveLastCharacter()
    {
        if (_text.Length > 0)
            _text.Length--;
    }

    /// <summary>Discards the whole draft.</summary>
    internal void Clear() => _text.Clear();
}
