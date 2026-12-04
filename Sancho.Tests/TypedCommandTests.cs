using Sancho.Console.Input;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The one pure classifier for a committed typed draft: a leading <c>!</c> is a
/// local command, a leading <c>/</c> is an unbatched agent message, and anything
/// else is ordinary text. Leading whitespace never disables a prefix because the
/// classifier trims first.
/// </summary>
public class TypedCommandTests
{
    [Theory]
    [InlineData("!echo hi", "echo hi")]
    [InlineData("!   ls", "ls")]
    [InlineData("  !echo hi  ", "echo hi")]
    public void BangWithPayloadIsALocalExecution(string draft, string expected)
    {
        var command = Assert.IsType<TypedCommand.LocalExecution>(TypedCommand.Parse(draft));

        Assert.Equal(expected, command.Command);
    }

    [Theory]
    [InlineData("hello")]
    [InlineData("?")]
    [InlineData("?!")]
    [InlineData("say !hi")]
    [InlineData("a /b")]
    public void OtherTextIsOrdinary(string draft)
    {
        var command = Assert.IsType<TypedCommand.Ordinary>(TypedCommand.Parse(draft));

        Assert.Equal(draft.Trim(), command.Text);
    }

    [Theory]
    [InlineData("!")]
    [InlineData("!   ")]
    [InlineData("   !  ")]
    public void LoneBangIsEmptyLocal(string draft)
        => Assert.IsType<TypedCommand.EmptyLocal>(TypedCommand.Parse(draft));

    [Theory]
    [InlineData("/")]
    [InlineData("/   ")]
    [InlineData("   /  ")]
    public void LoneSlashIsEmptyAgent(string draft)
        => Assert.IsType<TypedCommand.EmptyAgent>(TypedCommand.Parse(draft));

    [Fact]
    public void BangPayloadWithALineBreakIsRejected()
        => Assert.IsType<TypedCommand.InvalidLocal>(TypedCommand.Parse("!echo hi\nrm -rf /"));

    [Fact]
    public void SlashWithALineBreakIsForwardedUnchanged()
    {
        var command = Assert.IsType<TypedCommand.AgentMessage>(TypedCommand.Parse("/a\nb"));

        Assert.Equal("/a\nb", command.Message);
    }

    [Fact]
    public void SlashKeepsInternalSpacing()
    {
        var command = Assert.IsType<TypedCommand.AgentMessage>(TypedCommand.Parse("/ review"));

        Assert.Equal("/ review", command.Message);
    }

    [Fact]
    public void SlashIsTheWholeTrimmedDraft()
    {
        var command = Assert.IsType<TypedCommand.AgentMessage>(TypedCommand.Parse("  /review  "));

        Assert.Equal("/review", command.Message);
    }

    [Fact]
    public void UnionCasesAreExactlyTheRoutedSet()
        => ClosedUnionAssertions.AssertCases<TypedCommand>(
            "AgentMessage", "EmptyAgent", "EmptyLocal", "InvalidLocal", "LocalExecution", "Ordinary");
}
