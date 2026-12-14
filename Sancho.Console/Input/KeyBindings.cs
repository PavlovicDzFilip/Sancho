using Sancho.Console.UI;

namespace Sancho.Console.Input;

public static class KeyBindings
{
    public static InputCommand Map(ConsoleKeyInfo key)
    {
        if (key.Key == ConsoleKey.C && (key.Modifiers & ConsoleModifiers.Control) != 0)
            return new InputCommand.InterruptOrQuit();


        if (key.Key == ConsoleKey.F2)
            return new InputCommand.ToggleMicMute();
        if (key.Key == ConsoleKey.F3)
            return new InputCommand.ToggleOthersMute();
        if (key.Key == ConsoleKey.N && (key.Modifiers & ConsoleModifiers.Control) != 0)
            return new InputCommand.OpenAgentCreationDialog();
        if (key.Key == ConsoleKey.R && (key.Modifiers & ConsoleModifiers.Control) != 0)
            return new InputCommand.OpenSessionRenameDialog();
        if (key.Key == ConsoleKey.Delete && (key.Modifiers & ConsoleModifiers.Control) != 0)
            return new InputCommand.RemoveSelectedAgent();


        var shifted = (key.Modifiers & ConsoleModifiers.Shift) != 0;
        var target = shifted ? ScrollTarget.Queue : ScrollTarget.Chat;
        if (key.Key == ConsoleKey.UpArrow)
            return new InputCommand.Scroll(target, ScrollUnit.Line, ScrollDirection.Older);
        if (key.Key == ConsoleKey.DownArrow)
            return new InputCommand.Scroll(target, ScrollUnit.Line, ScrollDirection.Newer);
        if (key.Key == ConsoleKey.Tab && (key.Modifiers & ConsoleModifiers.Shift) != 0)
            return new InputCommand.SelectNextAgent();
        if (key.Key == ConsoleKey.LeftArrow)
            return new InputCommand.NavigateBack();
        if (key.Key == ConsoleKey.RightArrow)
            return new InputCommand.NavigateForward();
        if (key.Key == ConsoleKey.PageUp)
            return new InputCommand.Scroll(target, ScrollUnit.Page, ScrollDirection.Older);
        if (key.Key == ConsoleKey.PageDown)
            return new InputCommand.Scroll(target, ScrollUnit.Page, ScrollDirection.Newer);


        if ((key.Modifiers & (ConsoleModifiers.Control | ConsoleModifiers.Alt)) != 0)
            return new InputCommand.Ignore();


        if (key.Key == ConsoleKey.Enter || key.KeyChar is '\r' or '\n')
            return new InputCommand.CommitDraft();
        if (key.Key == ConsoleKey.Escape || key.KeyChar == '\u001b')
            return new InputCommand.ClearDraft();
        if (key.Key == ConsoleKey.Backspace || key.KeyChar == '\b')
            return new InputCommand.RemoveLastCharacter();
        if (key.KeyChar != '\0' && !char.IsControl(key.KeyChar))
            return new InputCommand.InsertCharacter(key.KeyChar);

        return new InputCommand.Ignore();
    }
}