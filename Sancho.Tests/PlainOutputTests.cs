using Sancho.Console;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The plain sink: one raw line per append, status only on change, the legend
/// once. The compatibility <c>Transcript.Set</c> path prints queued lines but
/// never the live delta.
/// </summary>
[Collection("Console capture")]
public class PlainOutputTests
{
    [Fact]
    public void AppendWritesTheGivenText()
    {
        var writer = new StringWriter();
        new PlainOutput(writer).Append("hello");

        Assert.Equal("hello" + Environment.NewLine, writer.ToString());
    }

    [Fact]
    public void StatusPrintsOnlyOnChange()
    {
        var writer = new StringWriter();
        var plain = new PlainOutput(writer);

        plain.PrintStatus("transcription: connected");
        plain.PrintStatus("transcription: connected");
        plain.PrintStatus("transcription: failed");

        var text = writer.ToString();
        Assert.Equal(1, Count(text, "transcription: connected"));
        Assert.Equal(1, Count(text, "transcription: failed"));
    }

    [Fact]
    public void LegendPrintsOnce()
    {
        var writer = new StringWriter();
        var plain = new PlainOutput(writer);

        plain.PrintLegend(["Ctrl+C — quit", "F2 — mute mic"]);
        plain.PrintLegend(["Ctrl+C — quit", "F2 — mute mic"]);

        var text = writer.ToString();
        Assert.Equal(1, Count(text, "Ctrl+C — quit"));
        Assert.Equal(1, Count(text, "F2 — mute mic"));
    }

    [Fact]
    public void IdLessSetPrintsQueuedLinesButNoDelta()
    {
        Assert.True(Display.IsOutputRedirected, "the test host must redirect stdout");
        var display = new Display();
        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            display.Transcript.Set(
                [
                    new Display.TranscriptLine("Me: hi", Display.HistoryColor.Me),
                    new Display.TranscriptLine("Others: yo", Display.HistoryColor.Others),
                ],
                currentDelta: "partial words");
        }
        finally
        {
            System.Console.SetOut(original);
        }

        var text = output.ToString();
        Assert.Contains("  ⏳ Me: hi", text);
        Assert.Contains("  ⏳ Others: yo", text);
        Assert.DoesNotContain("▶", text);
        Assert.DoesNotContain("\e[", text);
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }
}
