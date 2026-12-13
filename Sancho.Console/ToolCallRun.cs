using System.Text;

namespace Sancho.Console;

internal readonly record struct ToolCallSummary(string Name, string Preview, int UseCount, bool Failed);

internal sealed class ToolCallRun
{
    private string _name = "";
    private string _preview = "";
    private int _useCount;
    private bool _failed;


    internal void AddUse(string name, string preview)
    {
        if (_useCount == 0)
        {
            _name = name;
            _preview = CleanPreview(preview);
        }

        _useCount++;
    }


    internal void AddResult(bool isError)
    {
        if (_useCount == 0)
            return;

        _failed |= isError;
    }


    internal bool TryClose(out ToolCallSummary summary)
    {
        if (_useCount == 0)
        {
            summary = default;
            return false;
        }

        summary = new ToolCallSummary(_name, _preview, _useCount, _failed);
        Clear();
        return true;
    }


    internal void Discard() => Clear();


    private static string CleanPreview(string preview)
    {
        var plain = StyledText.ToPlain(preview);
        var builder = new StringBuilder(plain.Length);
        var pendingSpace = false;
        foreach (var character in plain)
        {
            if (char.IsControl(character) || char.IsWhiteSpace(character))
            {
                pendingSpace = builder.Length > 0;
                continue;
            }

            if (pendingSpace)
            {
                builder.Append(' ');
                pendingSpace = false;
            }

            builder.Append(character);
        }

        return builder.ToString();
    }

    private void Clear()
    {
        _name = "";
        _preview = "";
        _useCount = 0;
        _failed = false;
    }
}