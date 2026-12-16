using System.Runtime.CompilerServices;

namespace Sancho.Tests;

internal static class HeadlessTerminal
{
    // Without this, Terminal.Gui reaches the terminal that runs the tests through CONOUT$ and CONIN$,
    // even with output redirected, and draws on it and reads its keys during the UI tests.
    // DisableRealDriverIO is Terminal.Gui's own switch for test harnesses.
    [ModuleInitializer]
    internal static void Enable() => Environment.SetEnvironmentVariable("DisableRealDriverIO", "1");
}
