using System.Text;

namespace Sancho.Console;

/// <summary>
/// The redirected renderer: raw line output with no ANSI, status only when its
/// text changes, and the legend printed once. Writes resolve the destination at
/// write time so <c>Console.SetOut</c> after construction still lands in the
/// redirected writer. This is the renderer's plain path, not logging.
/// </summary>
public sealed class PlainOutput
{
    private readonly Func<TextWriter> _writer;
    private string? _lastStatus;
    private bool _legendPrinted;

    public PlainOutput(Func<TextWriter> writer) => _writer = writer;

    public PlainOutput(TextWriter writer) : this(() => writer)
    {
    }

    /// <summary>Writes one line with every ANSI escape sequence removed.</summary>
    public void Append(string text) => _writer().WriteLine(StripAnsi(text));

    /// <summary>Writes the status line only when its text has changed.</summary>
    public void PrintStatus(string text)
    {
        if (text == _lastStatus)
            return;
        _lastStatus = text;
        Append(text);
    }

    /// <summary>Writes the legend once per session.</summary>
    public void PrintLegend(IReadOnlyList<string> lines)
    {
        if (_legendPrinted)
            return;
        _legendPrinted = true;
        foreach (var line in lines)
            Append(line);
    }

    private static string StripAnsi(string text)
    {
        if (!text.Contains('\e'))
            return text;

        var plain = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] != '\e')
            {
                plain.Append(text[i]);
                continue;
            }

            // Skip the CSI introducer and its parameters up to the final byte.
            i++;
            if (i < text.Length && text[i] == '[')
                i++;
            while (i < text.Length && !char.IsLetter(text[i]))
                i++;
        }

        return plain.ToString();
    }
}
