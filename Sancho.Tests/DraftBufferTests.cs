using Sancho.Console;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The single-line draft rules, without a terminal: printable characters append
/// in order, Backspace removes the last, and a commit trims but keeps punctuation.
/// </summary>
public class DraftBufferTests
{
    [Fact]
    public void PrintableCharactersAppendInOrder()
    {
        var buffer = new DraftBuffer();
        foreach (var character in "hello")
            buffer.Append(character);

        Assert.Equal("hello", buffer.Text);
    }

    [Fact]
    public void BackspaceRemovesTheLastCharacter()
    {
        var buffer = new DraftBuffer();
        buffer.Set("abc");

        buffer.Backspace();

        Assert.Equal("ab", buffer.Text);
    }

    [Fact]
    public void BackspaceOnEmptyIsANoOp()
    {
        var buffer = new DraftBuffer();

        buffer.Backspace();

        Assert.Equal("", buffer.Text);
    }

    [Fact]
    public void ClearEmptiesTheBuffer()
    {
        var buffer = new DraftBuffer();
        buffer.Set("discard me");

        buffer.Clear();

        Assert.Equal("", buffer.Text);
    }

    [Fact]
    public void PendingTextIsTrimmed()
    {
        var buffer = new DraftBuffer();
        buffer.Set("  hello  ");

        Assert.Equal("hello", buffer.PendingText());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\t")]
    public void EmptyAndWhitespaceOnlyHaveNoPendingText(string draft)
    {
        var buffer = new DraftBuffer();
        buffer.Set(draft);

        Assert.Null(buffer.PendingText());
    }

    [Fact]
    public void PunctuationOnlyDraftHasPendingText()
    {
        var buffer = new DraftBuffer();
        buffer.Set("!!!");

        Assert.Equal("!!!", buffer.PendingText());
    }
}
