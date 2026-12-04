using Sancho.Console;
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

    [Theory]
    [InlineData(ConsoleKey.UpArrow, false, ScrollTarget.Chat, ScrollUnit.Line, ScrollDirection.Older)]
    [InlineData(ConsoleKey.DownArrow, false, ScrollTarget.Chat, ScrollUnit.Line, ScrollDirection.Newer)]
    [InlineData(ConsoleKey.PageUp, false, ScrollTarget.Chat, ScrollUnit.Page, ScrollDirection.Older)]
    [InlineData(ConsoleKey.PageDown, false, ScrollTarget.Chat, ScrollUnit.Page, ScrollDirection.Newer)]
    [InlineData(ConsoleKey.UpArrow, true, ScrollTarget.Queue, ScrollUnit.Line, ScrollDirection.Older)]
    [InlineData(ConsoleKey.DownArrow, true, ScrollTarget.Queue, ScrollUnit.Line, ScrollDirection.Newer)]
    [InlineData(ConsoleKey.PageUp, true, ScrollTarget.Queue, ScrollUnit.Page, ScrollDirection.Older)]
    [InlineData(ConsoleKey.PageDown, true, ScrollTarget.Queue, ScrollUnit.Page, ScrollDirection.Newer)]
    public void ScrollKeysMapToSemanticScrollCommands(
        ConsoleKey key, bool shift, ScrollTarget target, ScrollUnit unit, ScrollDirection direction)
    {
        var command = Assert.IsType<InputCommand.Scroll>(KeyBindings.Map(Key(key, shift: shift)));

        Assert.Equal(target, command.Target);
        Assert.Equal(unit, command.Unit);
        Assert.Equal(direction, command.Direction);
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
