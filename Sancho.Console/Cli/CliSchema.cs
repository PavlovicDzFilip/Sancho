using System.CommandLine;

namespace Sancho.Console.Cli;

/// <summary>Explicit command definitions shared by parsing and generated help; no reflection or service startup.</summary>
internal static class CliSchema
{
    internal static RootCommand CreateCommand()
    {
        var root = new RootCommand("Sancho — voice assistant: microphone → on-device transcription → your agent CLI.");
        root.Directives.Clear();
        root.Options.Add(new Option<bool>("--select-microphone") { Description = "Choose and remember the preferred microphone." });
        root.SetAction(_ => 0);
        root.Options.Single(option => option.Name == "--version").Aliases.Add("-v");
        root.Options.Single(option => option.Name == "--version").Recursive = true;
        root.Options.Add(new Option<string?>("--model")
        {
            Description = "Whisper size: tiny, base, small (default) or medium.",
            Recursive = true, Arity = ArgumentArity.ExactlyOne
        });
        foreach (var option in root.Options.OfType<Option<string?>>())
        {
            option.Arity = ArgumentArity.ExactlyOne;
        }
        return root;
    }

    internal static ParserConfiguration ParserConfiguration() => new()
    {
        // Preserve literal @values instead of expanding response files.
        ResponseFileTokenReplacer = null,
        EnablePosixBundling = false
    };
}
