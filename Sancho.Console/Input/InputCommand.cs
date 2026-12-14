using Sancho.Console.UI;

namespace Sancho.Console.Input;

public enum ScrollTarget
{
    Chat,


    Queue
}

public enum ScrollUnit
{
    Line,


    Page
}

public abstract record InputCommand
{
    public sealed record Scroll(ScrollTarget Target, ScrollUnit Unit, ScrollDirection Direction) : InputCommand;


    public sealed record ToggleMicMute : InputCommand;


    public sealed record ToggleOthersMute : InputCommand;


    public sealed record InterruptOrQuit : InputCommand;


    public sealed record InsertCharacter(char Character) : InputCommand;


    public sealed record RemoveLastCharacter : InputCommand;


    public sealed record CommitDraft : InputCommand;


    public sealed record ClearDraft : InputCommand;


    public sealed record OpenAgentCreationDialog : InputCommand;


    public sealed record OpenSessionRenameDialog : InputCommand;


    public sealed record SelectNextAgent : InputCommand;


    public sealed record RemoveSelectedAgent : InputCommand;


    public sealed record NavigateForward : InputCommand;


    public sealed record NavigateBack : InputCommand;


    public sealed record Ignore : InputCommand;
}