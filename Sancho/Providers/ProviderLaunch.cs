using Microsoft.Extensions.Logging;

namespace Sancho.Providers;

// How Sancho starts a Provider's CLI: the executable, and the arguments that come before the Provider's own, such as the entry point
// of an npm install, which runs on node.
internal sealed record ProviderLaunch(string Executable, IReadOnlyList<string> PrefixArguments)
{
    // Throws Win32Exception or InvalidOperationException when the process can't start.
    public ProviderProcess Start(IEnumerable<string> arguments, string directory, ILogger logger) =>
        ProviderProcess.Start(Executable, [.. PrefixArguments, .. arguments], directory, logger);

    // Windows' CreateProcess takes a command line of at most 32,767 characters, its terminating null included.
    public const int MaxCommandLineLength = 32766;

    // The length of the command line Process.Start builds on Windows: the executable in quotes, then each argument after a space, quoted and
    // escaped the way .NET quotes ArgumentList.
    public int CommandLineLength(IEnumerable<string> arguments)
    {
        var length = Executable.Length + 2;
        foreach (var argument in PrefixArguments.Concat(arguments))
        {
            length++;   // the space before the argument
            if (argument.Length > 0 && !argument.Any(c => char.IsWhiteSpace(c) || c == '"'))
            {
                length += argument.Length;
                continue;
            }

            length += 2;    // the quotes around it
            var backslashes = 0;
            foreach (var c in argument)
            {
                if (c == '\\')
                {
                    backslashes++;
                    continue;
                }

                // Backslashes before a quote are doubled, and the quote gets one more.
                length += c == '"' ? backslashes * 2 + 2 : backslashes + 1;
                backslashes = 0;
            }

            // Backslashes before the closing quote are doubled.
            length += backslashes * 2;
        }

        return length;
    }
}
