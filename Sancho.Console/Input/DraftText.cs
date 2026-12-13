using System.Text;

namespace Sancho.Console.Input;

internal sealed class DraftText
{
    private readonly StringBuilder _text = new();


    internal string Text => _text.ToString();


    internal string? PendingText
    {
        get
        {
            var trimmed = _text.ToString().Trim();
            return trimmed.Length == 0 ? null : trimmed;
        }
    }


    internal void Append(char character) => _text.Append(character);


    internal void RemoveLastCharacter()
    {
        if (_text.Length > 0)
            _text.Length--;
    }


    internal void Clear() => _text.Clear();
}