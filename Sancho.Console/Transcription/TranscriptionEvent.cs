namespace Sancho.Console.Transcription;

/// <summary>
/// Events yielded by <see cref="LocalTranscriptionService"/>:
/// transcription output and connection status.
/// </summary>
internal interface IAgentTranscriptionEvent
{
    string? AgentId { get; }
}

public abstract record TranscriptionEvent
{
    /// <summary>A partial transcription delta — display inline as the user speaks.</summary>
    public sealed record Delta(string Text) : TranscriptionEvent;

    /// <summary>
    /// A finalized utterance — the sentence to forward to Claude. In meeting
    /// mode, <see cref="FromMic"/> tags which stream it came from.
    /// </summary>
    public sealed record Completed(string Transcript, bool FromMic = false, string? AgentId = null) : TranscriptionEvent, IAgentTranscriptionEvent;

    /// <summary>
    /// Speech detected via silero VAD — drives the "hearing…" hint while that
    /// stream is still talking. <see cref="FromMic"/> is <c>true</c> for the
    /// microphone stream (<c>Me</c>), <c>false</c> for the system output
    /// (<c>Others</c>).
    /// </summary>
    public sealed record SpeechDetected(bool FromMic, string? AgentId = null) : TranscriptionEvent, IAgentTranscriptionEvent;

    /// <summary>
    /// An utterance ended and its whisper decode has started — drives the
    /// "transcribing…" hint until <see cref="TranscriptionEvent.Completed"/> or
    /// <see cref="TranscriptionEvent.CandidateDropped"/> arrives. <see cref="FromMic"/> is
    /// <c>true</c> for the microphone stream (<c>Me</c>), <c>false</c> for the
    /// system output (<c>Others</c>).
    /// </summary>
    public sealed record Decoding(bool FromMic, string? AgentId = null) : TranscriptionEvent, IAgentTranscriptionEvent;

    /// <summary>
    /// A decoded candidate was rejected (non-speech audio, empty, or
    /// tag/punctuation only). Terminal for the preceding <see cref="TranscriptionEvent.Decoding"/>;
    /// the UI returns to the idle listening prompt and nothing is forwarded.
    /// <see cref="FromMic"/> is <c>true</c> for the microphone stream
    /// (<c>Me</c>), <c>false</c> for the system output (<c>Others</c>).
    /// </summary>
    public sealed record CandidateDropped(bool FromMic, string? AgentId = null) : TranscriptionEvent, IAgentTranscriptionEvent;

    /// <summary>The connection is up — transcription is live.</summary>
    public sealed record Connected : TranscriptionEvent;

    /// <summary>The connection dropped — a reconnect attempt is scheduled.</summary>
    public sealed record Reconnecting(string Message) : TranscriptionEvent;

    /// <summary>All reconnect attempts failed — transcription has stopped.</summary>
    public sealed record Failed(string Message) : TranscriptionEvent;

    private TranscriptionEvent() { } // sealed hierarchy
}
