namespace Sancho.Console.Transcription;

/// <summary>
/// Who produced an utterance. Tagged by the transcription stream at the
/// source, so the orchestrator never has to infer the speaker from the text.
/// </summary>
public enum Speaker
{
    /// <summary>The local microphone — the person running Sancho.</summary>
    Me,

    /// <summary>System output — the other participants in a meeting.</summary>
    Others,
}
