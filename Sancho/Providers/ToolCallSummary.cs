namespace Sancho.Providers;

internal static class ToolCallSummary
{
    // A Tool call's summary on one line, cut to 80 characters.
    public static string OneLine(string text)
    {
        var oneLine = text.ReplaceLineEndings(" ").Trim();
        return oneLine.Length > 80 ? oneLine[..79] + "…" : oneLine;
    }
}
