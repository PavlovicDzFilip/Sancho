using Sancho.Console;
using Sancho.Console.Input;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Pure key→intent mapping: owned controls win first, then the input row's
/// commit/edit keys, then printable typing; everything else is ignored.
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
    public void F2MapsToToggleMicMute()
    {
        foreach (var key in new[]
                 {
                     Key(ConsoleKey.F2),
                     Key(ConsoleKey.F2, shift: true),
                     Key(ConsoleKey.F2, alt: true),
                     Key(ConsoleKey.F2, control: true),
                 })
            Assert.IsType<InputCommand.ToggleMicMute>(KeyBindings.Map(key));
    }

    [Fact]
    public void F3MapsToToggleOthersMute()
    {
        foreach (var key in new[]
                 {
                     Key(ConsoleKey.F3),
                     Key(ConsoleKey.F3, shift: true),
                     Key(ConsoleKey.F3, alt: true),
                     Key(ConsoleKey.F3, control: true),
                 })
            Assert.IsType<InputCommand.ToggleOthersMute>(KeyBindings.Map(key));
    }

    [Fact]
    public void TabIsIgnored()
    {
        Assert.IsType<InputCommand.Ignore>(KeyBindings.Map(Key(ConsoleKey.Tab)));
    }

    [Fact]
    public void ShiftTabSelectsNextAgent()
    {
        Assert.IsType<InputCommand.SelectNextAgent>(KeyBindings.Map(Key(ConsoleKey.Tab, shift: true)));
    }

    [Fact]
    public void ControlNOpensTheAgentPicker()
    {
        Assert.IsType<InputCommand.OpenAgentCreationDialog>(
            KeyBindings.Map(Key(ConsoleKey.N, 'n', control: true)));
    }

    [Fact]
    public void ControlROpensSessionRename()
    {
        Assert.IsType<InputCommand.OpenSessionRenameDialog>(
            KeyBindings.Map(Key(ConsoleKey.R, 'r', control: true)));
        Assert.Equal('r', Assert.IsType<InputCommand.InsertCharacter>(
            KeyBindings.Map(Key(ConsoleKey.R, 'r'))).Character);
    }

    [Fact]
    public void ControlDeleteRemovesTheSelectedAgent()
    {
        Assert.IsType<InputCommand.RemoveSelectedAgent>(
            KeyBindings.Map(Key(ConsoleKey.Delete, control: true)));
    }

    [Fact]
    public void LeftAndRightMapToDirectoryNavigation()
    {
        Assert.IsType<InputCommand.NavigateBack>(KeyBindings.Map(Key(ConsoleKey.LeftArrow)));
        Assert.IsType<InputCommand.NavigateForward>(KeyBindings.Map(Key(ConsoleKey.RightArrow)));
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
    public void PrintableCharactersInsert()
    {
        Assert.Equal(
            'a',
            Assert.IsType<InputCommand.InsertCharacter>(KeyBindings.Map(Key(ConsoleKey.A, 'a'))).Character);
        Assert.Equal(
            'Z',
            Assert.IsType<InputCommand.InsertCharacter>(
                KeyBindings.Map(Key(ConsoleKey.Z, 'Z', shift: true))).Character);
        Assert.Equal(
            ' ',
            Assert.IsType<InputCommand.InsertCharacter>(
                KeyBindings.Map(Key(ConsoleKey.Spacebar, ' '))).Character);
        Assert.Equal(
            '?',
            Assert.IsType<InputCommand.InsertCharacter>(
                KeyBindings.Map(Key(ConsoleKey.NoName, '?'))).Character);
    }

    [Fact]
    public void EnterCommitsTheDraft()
    {
        Assert.IsType<InputCommand.CommitDraft>(
            KeyBindings.Map(Key(ConsoleKey.Enter, '\r')));
        Assert.IsType<InputCommand.CommitDraft>(
            KeyBindings.Map(Key(ConsoleKey.NoName, '\r')));
    }

    [Fact]
    public void PastedNewlineCommits()
    {
        Assert.IsType<InputCommand.CommitDraft>(
            KeyBindings.Map(Key(ConsoleKey.NoName, '\n')));
    }

    [Fact]
    public void EscapeClearsTheDraft()
    {
        Assert.IsType<InputCommand.ClearDraft>(
            KeyBindings.Map(Key(ConsoleKey.Escape, '\u001b')));
        Assert.IsType<InputCommand.ClearDraft>(
            KeyBindings.Map(Key(ConsoleKey.NoName, '\u001b')));
    }

    [Fact]
    public void BackspaceRemovesTheLastCharacter()
    {
        Assert.IsType<InputCommand.RemoveLastCharacter>(
            KeyBindings.Map(Key(ConsoleKey.Backspace, '\b')));
        Assert.IsType<InputCommand.RemoveLastCharacter>(
            KeyBindings.Map(Key(ConsoleKey.NoName, '\b')));
    }

    [Fact]
    public void ControlCAndMuteKeysAndScrollKeepTheirOwners()
    {
        // These keys carry a character too; the owned branches must win before
        // the printable test can steal them.
        Assert.IsType<InputCommand.InterruptOrQuit>(
            KeyBindings.Map(Key(ConsoleKey.C, 'c', control: true)));
        Assert.IsType<InputCommand.ToggleMicMute>(
            KeyBindings.Map(Key(ConsoleKey.F2, '\0', shift: true)));
        Assert.IsType<InputCommand.ToggleOthersMute>(
            KeyBindings.Map(Key(ConsoleKey.F3, '\0', shift: true)));
        Assert.Equal(
            ScrollTarget.Queue,
            Assert.IsType<InputCommand.Scroll>(
                KeyBindings.Map(Key(ConsoleKey.UpArrow, '\0', shift: true))).Target);
    }

    [Fact]
    public void ControlAndAltCombinationsOtherThanCtrlCAreIgnored()
    {
        foreach (var key in new[]
                 {
                     Key(ConsoleKey.A, 'a', control: true),
                     Key(ConsoleKey.A, 'a', alt: true),
                     Key(ConsoleKey.Tab, '\t', control: true),
                     Key(ConsoleKey.Tab, '\t', alt: true),
                     Key(ConsoleKey.Home),
                     Key(ConsoleKey.End),
                     Key(ConsoleKey.Delete),
                     Key(ConsoleKey.F1),
                     Key(ConsoleKey.F12),
                     Key(ConsoleKey.Enter, '\r', control: true),
                     Key(ConsoleKey.Escape, '\u001b', control: true),
                 })
            Assert.IsType<InputCommand.Ignore>(KeyBindings.Map(key));
    }

    private static ConsoleKeyInfo Key(
        ConsoleKey key, char ch = '\0', bool shift = false, bool alt = false, bool control = false) =>
        new(ch, key, shift, alt, control);
}
