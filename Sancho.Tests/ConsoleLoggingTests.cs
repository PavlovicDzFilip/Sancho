using Xunit;

namespace Sancho.Tests;

[Collection("Console capture")]
public class ConsoleLoggingTests
{
    [Fact]
    public void MessageRendersRawWithAnsiPreserved()
    {
        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            using var logger = ConsoleLogging.CreateLogger();
            logger.Information("\e[38;5;214mcoloured\e[0m");
            logger.Debug("hidden");
        }
        finally
        {
            System.Console.SetOut(original);
        }

        var rendered = output.ToString();
        Assert.Equal("\e[38;5;214mcoloured\e[0m", rendered.TrimEnd('\r', '\n'));
        Assert.DoesNotContain("hidden", rendered);
    }
}
