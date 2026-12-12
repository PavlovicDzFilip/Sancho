using Sancho.Console.Cli;
using Xunit;

namespace Sancho.Tests;

public class CliArgsTests
{
    [Fact]
    public void ModelIsTheOnlyValueOption()
    {
        var parsed = CliArgs.Parse(["--model", "tiny"]);

        Assert.Equal("tiny", parsed.Model);
        Assert.False(parsed.ShowHelp);
        Assert.False(parsed.ShowVersion);
    }

    [Theory]
    [InlineData("--agent", "codex")]
    [InlineData("--dir", ".")]
    [InlineData("--notes", "")]
    [InlineData("--meeting", "")]
    [InlineData("config", "get")]
    public void RemovedStartupOptionsAndConfigCommandsAreRejected(string option, string value)
    {
        var args = value.Length == 0 ? new[] { option } : new[] { option, value };

        Assert.Throws<UsageError>(() => CliArgs.Parse(args));
    }

    [Fact]
    public void HelpAndVersionAreRecognized()
    {
        Assert.True(CliArgs.Parse(["--help"]).ShowHelp);
        Assert.True(CliArgs.Parse(["--version"]).ShowVersion);
    }
}
