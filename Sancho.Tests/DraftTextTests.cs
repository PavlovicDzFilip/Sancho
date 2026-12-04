using Sancho.Console.Input;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The pure draft rules: printable characters append in order, Backspace drops
/// only the last character, Esc-style clear empties, and a commit trims the
/// text and refuses to deliver an empty or whitespace-only line.
/// </summary>
public class DraftTextTests
{
    [Fact]
    public void PrintableCharactersAppendInOrder()
    {
        var draft = new DraftText();

        foreach (var character in "hello!")
            draft.Append(character);

        Assert.Equal("hello!", draft.Text);
    }

    [Fact]
    public void RemoveLastCharacterDropsTheLastCharacter()
    {
        var draft = new DraftText();
        foreach (var character in "abc")
            draft.Append(character);

        draft.RemoveLastCharacter();
        draft.Append('d');

        Assert.Equal("abd", draft.Text);
    }

    [Fact]
    public void RemoveLastCharacterOnEmptyIsANoOp()
    {
        var draft = new DraftText();

        draft.RemoveLastCharacter();

        Assert.Equal("", draft.Text);
    }

    [Fact]
    public void ClearEmptiesTheDraft()
    {
        var draft = new DraftText();
        foreach (var character in "abc")
            draft.Append(character);

        draft.Clear();

        Assert.Equal("", draft.Text);
        Assert.Null(draft.PendingText);
    }

    [Fact]
    public void PendingTextIsTrimmed()
    {
        var draft = new DraftText();
        foreach (var character in "  hello  ")
            draft.Append(character);

        Assert.Equal("hello", draft.PendingText);
    }

    [Fact]
    public void EmptyAndWhitespaceOnlyHaveNoPendingText()
    {
        var empty = new DraftText();
        Assert.Null(empty.PendingText);

        var whitespace = new DraftText();
        foreach (var character in " \t ")
            whitespace.Append(character);

        Assert.Null(whitespace.PendingText);
    }

    [Fact]
    public void PunctuationOnlyDraftHasPendingText()
    {
        var draft = new DraftText();
        foreach (var character in "?!")
            draft.Append(character);

        Assert.Equal("?!", draft.PendingText);
    }
}
