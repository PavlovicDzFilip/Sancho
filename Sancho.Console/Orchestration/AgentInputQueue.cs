using Sancho.Console.Transcription;

namespace Sancho.Console.Orchestration;

/// <summary>One queued utterance together with the speaker who produced it.</summary>
internal readonly record struct Utterance(string Text, Speaker Speaker);

/// <summary>Serializes speech batches against the backend's Ready handshake.</summary>
internal sealed class AgentInputQueue
{
    private readonly object _gate = new();
    private readonly List<Utterance> _pending = [];
    private bool _ready;
    private bool _stopped;

    public Utterance[] Snapshot() { lock (_gate) return _pending.ToArray(); }

    public void Add(string sentence, Speaker speaker = Speaker.Me)
    {
        lock (_gate)
        {
            if (!_stopped)
                _pending.Add(new Utterance(sentence, speaker));
        }
    }

    public void MarkReady() { lock (_gate) { if (!_stopped) _ready = true; } }
    public void Stop() { lock (_gate) { _stopped = true; _ready = false; } }

    /// <summary>
    /// Sends every pending utterance as one turn and returns the batch that was
    /// sent (so the caller can render each line in its speaker's colour).
    /// </summary>
    public Utterance[]? TrySend(Action<string> send)
    {
        lock (_gate)
        {
            if (!_ready || _stopped || _pending.Count == 0) return null;
            var batch = _pending.ToArray();
            var combined = string.Join(Environment.NewLine, batch.Select(u => u.Text));
            // Reserve before calling Send: a synchronous Ready callback must not
            // be overwritten, and rejected sends must leave the transcript intact.
            _ready = false;
            send(combined);
            _pending.Clear();
            return batch;
        }
    }
}
