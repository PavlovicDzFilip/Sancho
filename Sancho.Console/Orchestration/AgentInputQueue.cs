namespace Sancho.Console.Orchestration;

/// <summary>
/// One pending line and the speaker/stream it came from. <see cref="FromMic"/>
/// is <c>true</c> for the user's own stream — microphone speech in every mode
/// and a typed commit, which bypasses capture — and <c>false</c> for the system
/// output (<c>Others</c>); the single-stream modes are always the user's own.
/// </summary>
internal readonly record struct QueuedSpeech(string Text, bool FromMic);

/// <summary>Serializes speech batches against the backend's Ready handshake.</summary>
internal sealed class AgentInputQueue
{
    private readonly object _gate = new();
    private readonly List<QueuedSpeech> _pending = [];
    private bool _ready;
    private bool _stopped;

    public QueuedSpeech[] Snapshot() { lock (_gate) return [.. _pending]; }

    /// <summary>Queues a line from the user's own stream (the single-stream convenience).</summary>
    public bool Add(string sentence) => Add(sentence, fromMic: true);

    /// <summary>
    /// Queues one line and reports whether it was accepted. The stopped flag and
    /// the append share this lock, so the return is the single atomic authority
    /// for "accepted or refused" — there is no separate stopped-state query.
    /// </summary>
    public bool Add(string sentence, bool fromMic)
    {
        lock (_gate)
        {
            if (_stopped)
                return false;
            _pending.Add(new QueuedSpeech(sentence, fromMic));
            return true;
        }
    }

    public void MarkReady() { lock (_gate) { if (!_stopped) _ready = true; } }
    public void Stop() { lock (_gate) { _stopped = true; _ready = false; } }

    public QueuedSpeech[]? TrySend(Action<string> send)
    {
        lock (_gate)
        {
            if (!_ready || _stopped || _pending.Count == 0) return null;
            var batch = _pending.ToArray();
            var text = string.Join(Environment.NewLine, batch.Select(line => line.Text));
            // Reserve before calling Send: a synchronous Ready callback must not
            // be overwritten, and rejected sends must leave the transcript intact.
            _ready = false;
            send(text);
            _pending.Clear();
            return batch;
        }
    }
}
