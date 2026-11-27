namespace Sancho.Console.Orchestration;

/// <summary>
/// Routes a finalized transcript to the notes file (when present) or the agent
/// input queue. It holds no pause state: gating happens before a transcript
/// exists, so a flushed pre-pause utterance is delivered normally and paused
/// audio never arrives here at all.
/// </summary>
internal sealed class TranscriptSink(Action<string>? appendNote, AgentInputQueue queue)
{
    public void Deliver(string sentence)
    {
        if (appendNote is not null)
            appendNote(sentence);
        else
            queue.Add(sentence);
    }
}
