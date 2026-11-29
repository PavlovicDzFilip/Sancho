namespace Sancho.Console.Input;

/// <summary>
/// One semantic input intent the <see cref="Orchestration.Orchestrator"/> can
/// act on. <see cref="KeyBindings"/> is the only producer; the Orchestrator
/// handles every case.
/// </summary>
public abstract record InputCommand
{
    /// <summary>Toggle microphone mute.</summary>
    public sealed record ToggleMute : InputCommand;

    /// <summary>
    /// Stop the in-flight assistant turn, or quit when pressed again inside the
    /// quit window while that turn is unresolved.
    /// </summary>
    public sealed record InterruptOrQuit : InputCommand;

    /// <summary>
    /// No intent: an unbound key maps here so <see cref="KeyBindings"/> is
    /// total. The key reader skips it and never dispatches it.
    /// </summary>
    public sealed record Ignore : InputCommand;
}
