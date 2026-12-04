using System.Globalization;
using System.Text;
using Spectre.Console;

namespace Sancho.Console;

/// <summary>
/// Translates the app's SGR-coloured strings into Spectre runs. This is the one
/// place the app's ANSI dialect meets Spectre; nothing else parses escapes.
/// </summary>
internal static class StyledText
{
    /// <summary>One run of visible text sharing a single style.</summary>
    internal readonly record struct Run(string Text, Style Style);

    /// <summary>
    /// The visible text of an SGR-coloured string: it reuses <see cref="Parse"/>,
    /// so the dialect's one escape loop also owns plain-string stripping.
    /// </summary>
    internal static string ToPlain(string text)
    {
        if (text.IndexOf('\e') < 0)
            return text;
        return string.Concat(Parse(text).Select(run => run.Text));
    }

    /// <summary>
    /// Splits an SGR-coloured string into styled runs. Escape sequences are
    /// removed from the text; unknown parameters fall back to the current
    /// style instead of throwing.
    /// </summary>
    internal static IReadOnlyList<Run> Parse(string text)
    {
        var runs = new List<Run>();
        var buffer = new StringBuilder();
        var foreground = Color.Default;
        var decoration = Decoration.None;

        void Flush()
        {
            if (buffer.Length == 0)
                return;
            runs.Add(new Run(buffer.ToString(), new Style(foreground, decoration: decoration)));
            buffer.Clear();
        }

        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\e' && i + 1 < text.Length && text[i + 1] == '[')
            {
                var end = text.IndexOf('m', i + 2);
                if (end < 0)
                    break; // malformed sequence: drop the rest rather than render it

                Flush();
                ApplySgr(text.AsSpan(i + 2, end - i - 2), ref foreground, ref decoration);
                i = end;
                continue;
            }

            buffer.Append(text[i]);
        }

        Flush();

        if (runs.Count == 0)
            runs.Add(new Run("", Style.Plain));
        return runs;
    }

    private static void ApplySgr(ReadOnlySpan<char> parameters, ref Color foreground, ref Decoration decoration)
    {
        if (parameters.IsEmpty)
        {
            Reset(ref foreground, ref decoration);
            return;
        }

        var index = 0;
        while (index <= parameters.Length)
        {
            var end = parameters[index..].IndexOf(';');
            var token = end < 0 ? parameters[index..] : parameters[index..(index + end)];
            index += end < 0 ? parameters.Length + 1 : end + 1;

            if (!int.TryParse(token, NumberStyles.Integer, CultureInfo.InvariantCulture, out var code))
                continue;

            switch (code)
            {
                case 0:
                    Reset(ref foreground, ref decoration);
                    break;
                case 1:
                    decoration |= Decoration.Bold;
                    break;
                case 2:
                    decoration |= Decoration.Dim;
                    break;
                case 22:
                    decoration &= ~(Decoration.Bold | Decoration.Dim);
                    break;
                case 39:
                    foreground = Color.Default;
                    break;
                case >= 30 and <= 37:
                    foreground = Color.FromInt32(code - 30);
                    break;
                case 38:
                    // 38;5;n selects a 256-colour palette entry.
                    if (TryReadPaletteIndex(parameters, ref index, out var palette))
                        foreground = Color.FromInt32(palette);
                    break;
                case >= 90 and <= 97:
                    foreground = Color.FromInt32(code - 90 + 8);
                    break;
            }
        }
    }

    private static bool TryReadPaletteIndex(ReadOnlySpan<char> parameters, ref int index, out int palette)
    {
        palette = 0;
        var end = parameters[index..].IndexOf(';');
        var mode = end < 0 ? parameters[index..] : parameters[index..(index + end)];
        index += end < 0 ? parameters.Length + 1 : end + 1;
        if (!int.TryParse(mode, NumberStyles.Integer, CultureInfo.InvariantCulture, out var modeCode)
            || modeCode != 5)
            return false;

        end = parameters[index..].IndexOf(';');
        var value = end < 0 ? parameters[index..] : parameters[index..(index + end)];
        index += end < 0 ? parameters.Length + 1 : end + 1;
        return int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out palette);
    }

    private static void Reset(ref Color foreground, ref Decoration decoration)
    {
        foreground = Color.Default;
        decoration = Decoration.None;
    }
}
