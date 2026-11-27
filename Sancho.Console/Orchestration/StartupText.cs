namespace Sancho.Console.Orchestration;

/// <summary>
/// Composes the per-mode startup banner so the typed-input hint is present in
/// every mode without duplicating the banner strings at each call site.
/// </summary>
internal static class StartupText
{
    internal const string TypedHint = "⌨ Type a message, press Enter to send, Esc to cancel.";

    internal static string[] For(bool notesMode, bool meetingMode, string? notesFileName)
    {
        var lines = new List<string>();
        if (notesMode)
        {
            lines.Add($"📝 Transcribing to {notesFileName} — the assistant is not involved.");
            lines.Add($"   {TypedHint}");
            lines.Add("   Speak naturally. Press CTRL + C to stop.");
        }
        else
        {
            lines.Add("🎤 Live transcription + assistant started.");
            lines.Add("   Flags: --continue / -c   pick a previous session to resume");
            lines.Add($"   {TypedHint}");
            lines.Add("   Speak naturally. Press CTRL + C to stop.");
        }

        if (meetingMode)
            lines.Add("🔊 Meeting mode — mic + system output, lines labeled Me/Others.");

        return lines.ToArray();
    }
}
