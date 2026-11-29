using Sancho.Console.Input;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Pure key→intent mapping: Ctrl+C interrupts or quits, F2 toggles mute, and
/// every unbound key is ignored.
/// </summary>
public class KeyBindingsTests
{
    [Fact]
    public void ControlCMapsToInterruptOrQuit()
    {
        foreach (var key in new[]
                 {
                     Key(ConsoleKey.C, '\u0003', control: true),
                     Key(ConsoleKey.C, '\u0003', shift: true, control: true),
                     Key(ConsoleKey.C, '\u0003', alt: true, control: true),
                 })
            Assert.IsType<InputCommand.InterruptOrQuit>(KeyBindings.Map(key));
    }

    [Fact]
    public void F2MapsToToggleMute()
    {
        foreach (var key in new[]
                 {
                     Key(ConsoleKey.F2),
                     Key(ConsoleKey.F2, shift: true),
                     Key(ConsoleKey.F2, alt: true),
                     Key(ConsoleKey.F2, control: true),
                 })
            Assert.IsType<InputCommand.ToggleMute>(KeyBindings.Map(key));
    }

    [Fact]
    public void OtherKeysAreIgnored()
    {
        foreach (var key in new[]
                 {
                     Key(ConsoleKey.A, 'a'),
                     Key(ConsoleKey.Escape),
                     Key(ConsoleKey.Enter),
                     Key(ConsoleKey.Backspace),
                     Key(ConsoleKey.UpArrow),
                     Key(ConsoleKey.DownArrow),
                     Key(ConsoleKey.LeftArrow),
                     Key(ConsoleKey.RightArrow),
                     Key(ConsoleKey.F1),
                     Key(ConsoleKey.F12),
                     Key(ConsoleKey.A, 'a', control: true),
                     Key(ConsoleKey.Escape, control: true),
                 })
            Assert.IsType<InputCommand.Ignore>(KeyBindings.Map(key));
    }

    private static ConsoleKeyInfo Key(
        ConsoleKey key, char ch = '\0', bool shift = false, bool alt = false, bool control = false) =>
        new(ch, key, shift, alt, control);
}
