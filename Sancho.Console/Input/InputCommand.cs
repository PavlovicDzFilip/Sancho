namespace Sancho.Console.Input;

/// <summary>Which pane a scroll intent targets.</summary>
public enum ScrollTarget
{
    /// <summary>The chat history pane.</summary>
    Chat,

    /// <summary>The queued-message pane.</summary>
    Queue,
}

/// <summary>How far one scroll intent moves.</summary>
public enum ScrollUnit
{
    /// <summary>One row.</summary>
    Line,

    /// <summary>One viewport, minus the overlap row.</summary>
    Page,
}

/// <summary>
/// One semantic input intent the <see cref="Orchestration.Orchestrator"/> can
/// act on. <see cref="KeyBindings"/> is the only producer; the Orchestrator
/// handles every case.
/// </summary>
public abstract record InputCommand
{
    /// <summary>Scroll one pane by a line or a page, toward older or newer rows.</summary>
    public sealed record Scroll(ScrollTarget Target, ScrollUnit Unit, ScrollDirection Direction) : InputCommand;

    /// <summary>Toggle microphone mute.</summary>
    public sealed record ToggleMicMute : InputCommand;

    /// <summary>Toggle the Others/system-output stream mute.</summary>
    public sealed record ToggleOthersMute : InputCommand;

    /// <summary>
    /// Stop the in-flight assistant turn, or quit when pressed again inside the
    /// quit window while that turn is unresolved.
    /// </summary>
    public sealed record InterruptOrQuit : InputCommand;

    /// <summary>Append one printable character to the input draft.</summary>
    public sealed record InsertCharacter(char Character) : InputCommand;

    /// <summary>Delete the last character of the input draft; a no-op when empty.</summary>
    public sealed record RemoveLastCharacter : InputCommand;

    /// <summary>Deliver the trimmed draft, then clear it when delivery is accepted.</summary>
    public sealed record CommitDraft : InputCommand;

    /// <summary>Discard a non-empty input draft without delivering it.</summary>
    public sealed record ClearDraft : InputCommand;

    /// <summary>Open the New Agent picker.</summary>
    public sealed record OpenAgentCreationDialog : InputCommand;

    /// <summary>Open the name editor for the selected roster-backed session.</summary>
    public sealed record OpenSessionRenameDialog : InputCommand;

    /// <summary>Select the next agent in roster order, wrapping at the end.</summary>
    public sealed record SelectNextAgent : InputCommand;

    /// <summary>Remove the selected agent from this run and its roster.</summary>
    public sealed record RemoveSelectedAgent : InputCommand;

    /// <summary>Move into the selected directory in a directory picker.</summary>
    public sealed record NavigateForward : InputCommand;

    /// <summary>Move to the parent directory in a directory picker.</summary>
    public sealed record NavigateBack : InputCommand;

    /// <summary>
    /// No intent: an unbound key maps here so <see cref="KeyBindings"/> is
    /// total. The key reader skips it and never dispatches it.
    /// </summary>
    public sealed record Ignore : InputCommand;
}
