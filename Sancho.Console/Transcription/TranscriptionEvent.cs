namespace Sancho.Console.Transcription;

/// <summary>
/// Events yielded by <see cref="ITranscriptionService"/>:
/// transcription output and connection status.
/// </summary>
public abstract record TranscriptionEvent
{
    /// <summary>A partial transcription delta — display inline as the user speaks.</summary>
    public sealed record Delta(string Text) : TranscriptionEvent;

    /// <summary>
    /// A finalized utterance — the sentence to forward to Claude. In meeting
    /// mode, <see cref="FromMic"/> tags which stream it came from.
    /// </summary>
    public sealed record Completed(string Transcript, bool FromMic = false) : TranscriptionEvent;

    /// <summary>
    /// Speech detected via silero VAD — drives the "hearing…" hint while that
    /// stream is still talking. <see cref="FromMic"/> is <c>true</c> for the
    /// microphone stream (<c>Me</c>), <c>false</c> for the system output
    /// (<c>Others</c>).
    /// </summary>
    public sealed record SpeechDetected(bool FromMic) : TranscriptionEvent;

    /// <summary>
    /// An utterance ended and its whisper decode has started — drives the
    /// "transcribing…" hint until <see cref="Completed"/> or
    /// <see cref="CandidateDropped"/> arrives. A segment too short to decode
    /// skips this and emits <see cref="CandidateDropped"/> directly.
    /// <see cref="FromMic"/> is <c>true</c> for the microphone stream
    /// (<c>Me</c>), <c>false</c> for the system output (<c>Others</c>).
    /// </summary>
    public sealed record Decoding(bool FromMic) : TranscriptionEvent;

    /// <summary>
    /// A candidate was dropped (non-speech audio, empty, tag/punctuation only,
    /// or speech announced but too short to decode). Terminal for the
    /// preceding speech onset — a <see cref="Decoding"/> may not have been
    /// emitted — so every announced onset has exactly one terminal event. The
    /// UI returns to the idle listening prompt and nothing is forwarded.
    /// <see cref="FromMic"/> is <c>true</c> for the microphone stream
    /// (<c>Me</c>), <c>false</c> for the system output (<c>Others</c>).
    /// </summary>
    public sealed record CandidateDropped(bool FromMic) : TranscriptionEvent;

    /// <summary>The connection is up — transcription is live.</summary>
    public sealed record Connected : TranscriptionEvent;

    /// <summary>The connection dropped — a reconnect attempt is scheduled.</summary>
    public sealed record Reconnecting(string Message) : TranscriptionEvent;

    /// <summary>All reconnect attempts failed — transcription has stopped.</summary>
    public sealed record Failed(string Message) : TranscriptionEvent;

    private TranscriptionEvent() { } // sealed hierarchy
}
