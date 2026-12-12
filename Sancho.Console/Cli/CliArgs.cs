using System.CommandLine;

namespace Sancho.Console.Cli;

/// <summary>Thrown for malformed command lines; the message is shown with a usage hint.</summary>
public sealed class UsageError(string message) : Exception(message);

/// <summary>The supported startup arguments for <c>sancho</c>.</summary>
public sealed record CliArgs(string? Model, bool ShowHelp, bool ShowVersion, bool SelectMicrophone = false)
{
    public static CliArgs Parse(string[] args)
    {
        var root = CliSchema.CreateCommand();
        var parsed = root.Parse(args, CliSchema.ParserConfiguration());
        var help = parsed.GetResult("--help") is not null;
        var version = parsed.GetResult("--version") is not null;
        if (help && version)
        {
            var tokens = parsed.Tokens.ToList();
            var helpToken = parsed.GetResult(root.Options.Single(option => option.Name == "--help"))!.IdentifierToken;
            var versionToken = parsed.GetResult(root.Options.Single(option => option.Name == "--version"))!.IdentifierToken;
            help = tokens.IndexOf(helpToken!) < tokens.IndexOf(versionToken!);
            version = !help;
        }

        if (!help && !version && parsed.Errors.Count > 0)
            throw new UsageError(string.Join(Environment.NewLine, parsed.Errors.Select(error => error.Message)));

        return new CliArgs(parsed.GetValue<string?>("--model"), help, version, parsed.GetValue<bool>("--select-microphone"));
    }
}
