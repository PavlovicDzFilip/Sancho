using Microsoft.Extensions.Logging;

namespace Sancho.Providers;

// How Sancho starts a Provider's CLI: the executable, and the arguments that come before the Provider's own, such as the entry point
// of an npm install, which runs on node.
internal sealed record ProviderLaunch(string Executable, IReadOnlyList<string> PrefixArguments)
{
    // Throws Win32Exception or InvalidOperationException when the process can't start.
    public ProviderProcess Start(IEnumerable<string> arguments, string directory, ILogger logger) =>
        ProviderProcess.Start(Executable, [.. PrefixArguments, .. arguments], directory, logger);
}
