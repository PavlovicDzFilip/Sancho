using Sancho.Providers;

namespace Sancho.Tests;

public class ProviderLaunchTests
{
    [Fact]
    public void CommandLineLength_PlainArguments_CountsTheExecutableInQuotesAndEachArgumentWithItsSpace()
    {
        var launch = new ProviderLaunch(@"C:\node.exe", ["index.js"]);

        Assert.Equal(29, launch.CommandLineLength(["-p", "abc"]));
    }

    [Theory]
    [InlineData(@"a b", @"""a b""")]
    [InlineData(@"", @"""""")]
    [InlineData(@"say ""hi""", @"""say \""hi\""""")]
    [InlineData(@"C:\dir with space\", @"""C:\dir with space\\""")]
    [InlineData(@"a\""b", @"""a\\\""b""")]
    [InlineData(@"C:\plain\path", @"C:\plain\path")]
    [InlineData(@"two\\ ""x""", @"""two\\ \""x\""""")]
    public void CommandLineLength_OneArgument_CountsItQuotedAndEscapedLikeDotNet(string argument, string quoted)
    {
        var launch = new ProviderLaunch("x.exe", []);

        Assert.Equal("\"x.exe\"".Length + 1 + quoted.Length, launch.CommandLineLength([argument]));
    }
}
