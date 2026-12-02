using System.Text;

namespace Sancho.Console;

/// <summary>
/// The redirected output contract: help once, each event once, status only when
/// its text changes, and never the live partial, the pending marker or the
/// meter. No escape bytes leave this class.
/// </summary>
internal sealed class PlainOutput(TextWriter output)
{
    private bool _helpWritten;
    private bool _doneWritten;
    private string? _lastStatus;

    internal void Help(IReadOnlyList<string> lines)
    {
        if (_helpWritten)
            return;
        _helpWritten = true;
        foreach (var line in lines)
            output.WriteLine(StripAnsi(line));
    }

    /// <summary>Writes one chat/event line exactly once.</summary>
    internal void Line(string text) => output.WriteLine(StripAnsi(text));

    /// <summary>Writes the status only when its plain text changes.</summary>
    internal void Status(string text)
    {
        if (_lastStatus == text)
            return;
        _lastStatus = text;
        output.WriteLine(text);
    }

    /// <summary>Writes the farewell line once.</summary>
    internal void Done()
    {
        if (_doneWritten)
            return;
        _doneWritten = true;
        output.WriteLine("✅ Done.");
    }

    private static string StripAnsi(string text)
    {
        if (text.IndexOf('\e') < 0)
            return text;

        var plain = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\e' && i + 1 < text.Length && text[i + 1] == '[')
            {
                var end = text.IndexOf('m', i + 2);
                if (end < 0)
                    break;
                i = end;
                continue;
            }

            plain.Append(text[i]);
        }

        return plain.ToString();
    }
}
