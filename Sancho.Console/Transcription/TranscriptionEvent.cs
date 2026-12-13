namespace Sancho.Console.Transcription;

internal interface IAgentTranscriptionEvent
{
    string? AgentId { get; }
}

public abstract record TranscriptionEvent
{
    public sealed record Delta(string Text) : TranscriptionEvent;


    public sealed record Completed(string Transcript, bool FromMic = false, string? AgentId = null)
        : TranscriptionEvent, IAgentTranscriptionEvent;


    public sealed record SpeechDetected(bool FromMic, string? AgentId = null)
        : TranscriptionEvent, IAgentTranscriptionEvent;


    public sealed record Decoding(bool FromMic, string? AgentId = null) : TranscriptionEvent, IAgentTranscriptionEvent;


    public sealed record CandidateDropped(bool FromMic, string? AgentId = null)
        : TranscriptionEvent, IAgentTranscriptionEvent;


    public sealed record Connected : TranscriptionEvent;


    public sealed record Reconnecting(string Message) : TranscriptionEvent;


    public sealed record Failed(string Message) : TranscriptionEvent;

    private TranscriptionEvent()
    {
    }
}