using Sancho.Console;
using Spectre.Console;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The one-row fold contract for a hinted line: exactly one row at the content
/// width, a grapheme/cell-safe head trimmed with a trailing ellipsis, and the
/// protected count/failure tail never cut.
/// </summary>
public class TextFoldTests
{
    private const int ContentWidth = 58;

    [Fact]
    public void HintedLongLineFoldsToOneRowEndingInEllipsis()
    {
        var line = new StyledLine("🔧 Tool Call Bash: " + new string('x', 120), "\e[2m", new FoldHint(""));

        var row = Assert.Single(TextFold.FoldLine(line, ContentWidth));

        Assert.EndsWith("…", row.Text);
        Assert.True(row.Text.GetCellWidth() <= ContentWidth);
        Assert.Equal("\e[2m", row.Ansi);
        Assert.Null(row.Hint);
    }

    [Fact]
    public void HintedLineKeepsTheCountAndFailureTailIntact()
    {
        const string tail = " (+3) ✗";
        var line = new StyledLine(
            "🔧 Tool Call Bash: " + new string('x', 120) + tail, "\e[2m", new FoldHint(tail));

        var row = Assert.Single(TextFold.FoldLine(line, ContentWidth));

        Assert.EndsWith(tail, row.Text);
        Assert.Contains("…", row.Text);
        Assert.True(row.Text.GetCellWidth() <= ContentWidth);
    }

    [Fact]
    public void MixedWidthPreviewIsCutOnATextElementBoundary()
    {
        // CJK (two cells) mixed with an emoji ZWJ sequence: no element may split.
        const string label = "🔧 Tool Call Bash: ";
        var preview = string.Concat(Enumerable.Repeat("漢🙂👩‍🚀", 20));
        var line = new StyledLine(label + preview, null, new FoldHint(""));

        var row = Assert.Single(TextFold.FoldLine(line, ContentWidth));
        var body = row.Text[..^1]; // without the trailing ellipsis

        Assert.True(row.Text.GetCellWidth() <= ContentWidth);
        Assert.EndsWith("…", row.Text);

        // The retained head is a text-element-aligned prefix of the raw line, so
        // the cut never lands inside a CJK or emoji grapheme.
        Assert.StartsWith(label, body);
        var retained = body[label.Length..];
        var boundary = retained.Length;
        var starts = System.Globalization.StringInfo.ParseCombiningCharacters(preview);
        Assert.True(
            boundary == preview.Length || Array.IndexOf(starts, boundary) >= 0,
            "the cut must fall on a text-element boundary");
        Assert.Equal(preview[..boundary], retained);
    }

    [Fact]
    public void HintedLineThatFitsIsUnchangedAndHintless()
    {
        var line = new StyledLine("🔧 Tool Call Bash: ls", "\e[2m", new FoldHint(" (+1)"));

        var row = Assert.Single(TextFold.FoldLine(line, ContentWidth));

        Assert.Equal("🔧 Tool Call Bash: ls", row.Text);
        Assert.Equal("\e[2m", row.Ansi);
        Assert.Null(row.Hint);
    }

    [Fact]
    public void NonPositiveWidthReturnsTheTextUnchangedAndHintless()
    {
        var line = new StyledLine("🔧 Tool Call Bash: " + new string('x', 90), null, new FoldHint(""));

        var row = Assert.Single(TextFold.FoldLine(line, 0));

        Assert.Equal(line.Text, row.Text);
        Assert.Null(row.Hint);
    }

    [Fact]
    public void ChatFoldCacheFoldsAHintedLineToOneSpanAndRetrimsOnWidthChange()
    {
        const string tail = " (+4)";
        var text = "🔧 Tool Call Bash: " + new string('x', 60) + tail;
        var lines = new[] { new StyledLine(text, null, new FoldHint(tail)) };
        var cache = new ChatFoldCache();

        var wide = cache.Refresh(lines, 88, 0);
        var wideRow = Assert.Single(wide.Rows);
        Assert.Equal(text, wideRow.Text);

        var narrow = cache.Refresh(lines, ContentWidth, 0);
        var narrowRow = Assert.Single(narrow.Rows);
        Assert.EndsWith("…" + tail, narrowRow.Text);
        Assert.True(narrowRow.Text.GetCellWidth() <= ContentWidth);
        Assert.True(cache.LinesFolded > 1, "the width change must re-fold, not re-emit");
    }
}
