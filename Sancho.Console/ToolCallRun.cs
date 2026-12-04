using System.Text;

namespace Sancho.Console;

/// <summary>
/// One closed run of successive tool calls: the first call's name and cleaned
/// preview, how many calls the run held, and whether any result failed. Only a
/// run with at least one use yields a summary.
/// </summary>
internal readonly record struct ToolCallSummary(string Name, string Preview, int UseCount, bool Failed);

/// <summary>
/// Accumulates one maximal run of <c>ToolUse</c>/<c>ToolResult</c> events and
/// yields the run once when it closes. It owns no output and no width; every
/// call is made on the single agent-event consumer thread.
/// </summary>
internal sealed class ToolCallRun
{
    private string _name = "";
    private string _preview = "";
    private int _useCount;
    private bool _failed;

    /// <summary>Records a call start; only the first call's name and preview are kept.</summary>
    internal void AddUse(string name, string preview)
    {
        if (_useCount == 0)
        {
            _name = name;
            _preview = CleanPreview(preview);
        }

        _useCount++;
    }

    /// <summary>Records a completion; failure is sticky. A result before any use is ignored.</summary>
    internal void AddResult(bool isError)
    {
        if (_useCount == 0)
            return;

        _failed |= isError;
    }

    /// <summary>Yields the closed run once and empties it; false when no call was recorded.</summary>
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

    /// <summary>Empties the run without yielding it (the run was suppressed).</summary>
    internal void Discard() => Clear();

    /// <summary>
    /// Reduces a raw preview to one visible line: ANSI stripped, control
    /// characters and whitespace runs collapsed to one space, ends trimmed.
    /// </summary>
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
