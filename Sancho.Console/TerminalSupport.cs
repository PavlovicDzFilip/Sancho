using System.Runtime.InteropServices;

namespace Sancho.Console;

internal static class TerminalSupport
{
    private const int StdOutputHandle = -11;
    private const uint EnableVirtualTerminalProcessing = 0x0004;

    internal static void EnsureAnsiSupport()
    {
        if (System.Console.IsOutputRedirected)
            throw new InvalidOperationException("Sancho does not support plain output.");

        if (OperatingSystem.IsWindows())
        {
            var handle = GetStdHandle(StdOutputHandle);
            if (handle == IntPtr.Zero || handle == new IntPtr(-1) ||
                !GetConsoleMode(handle, out var mode) ||
                (!SetConsoleMode(handle, mode | EnableVirtualTerminalProcessing) &&
                 (mode & EnableVirtualTerminalProcessing) == 0))
                throw new InvalidOperationException("Sancho requires a terminal that supports ANSI output.");

            return;
        }

        if (string.Equals(Environment.GetEnvironmentVariable("TERM"), "dumb", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Sancho requires a terminal that supports ANSI output.");
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr GetStdHandle(int standardHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetConsoleMode(IntPtr consoleHandle, out uint mode);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetConsoleMode(IntPtr consoleHandle, uint mode);
}
