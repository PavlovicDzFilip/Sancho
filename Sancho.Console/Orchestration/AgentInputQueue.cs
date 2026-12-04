namespace Sancho.Console.Orchestration;

/// <summary>
/// One pending line and the speaker/stream it came from. <see cref="FromMic"/>
/// is <c>true</c> for the user's own stream — microphone speech in every mode
/// and a typed commit, which bypasses capture — and <c>false</c> for the system
/// output (<c>Others</c>); the single-stream modes are always the user's own.
/// </summary>
internal readonly record struct QueuedSpeech(string Text, bool FromMic);

/// <summary>
/// Serializes speech batches against the backend's Ready handshake. One
/// unbatched lane carries agent messages that must stay whole (a typed
/// <c>/</c> line): it is drained alone and ahead of the ordinary speech batch,
/// but the queue never interprets what either lane means.
/// </summary>
internal sealed class AgentInputQueue
{
    private readonly object _gate = new();
    private readonly List<QueuedSpeech> _pending = [];
    private readonly List<QueuedSpeech> _verbatim = [];
    private bool _ready;
    private bool _stopped;

    public QueuedSpeech[] Snapshot() { lock (_gate) return [.. _verbatim, .. _pending]; }

    /// <summary>Queues a line from the user's own stream (the single-stream convenience).</summary>
    public bool Add(string sentence) => Add(sentence, fromMic: true);

    /// <summary>
    /// Queues one line and reports whether it was accepted. The stopped flag and
    /// the append share this lock, so the return is the single atomic authority
    /// for "accepted or refused" — there is no separate stopped-state query.
    /// </summary>
    public bool Add(string sentence, bool fromMic) => Enqueue(_pending, sentence, fromMic);

    /// <summary>
    /// Queues one whole message for the unbatched lane. It is sent exactly as
    /// stored — never joined with other lines — so a leading typed prefix stays
    /// at the front of the message the backend receives. It always belongs to
    /// the user's own stream, so the transcript may use the <c>Me</c> colour.
    /// </summary>
    public bool AddVerbatim(string message) => Enqueue(_verbatim, message, fromMic: true);

    private bool Enqueue(List<QueuedSpeech> lane, string text, bool fromMic)
    {
        lock (_gate)
        {
            if (_stopped)
                return false;
            lane.Add(new QueuedSpeech(text, fromMic));
            return true;
        }
    }

    public void MarkReady() { lock (_gate) { if (!_stopped) _ready = true; } }
    public void Stop() { lock (_gate) { _stopped = true; _ready = false; } }

    public QueuedSpeech[]? TrySend(Action<string> send)
    {
        lock (_gate)
        {
            if (!_ready || _stopped) return null;

            // The unbatched lane wins: it is drained one item at a time, ahead
            // of any speech queued earlier, so a typed '/' is never merged or
            // pushed behind speech. Remove only after Send returns: a throwing
            // send retains the item and still needs a fresh Ready.
            if (_verbatim.Count > 0)
            {
                var item = _verbatim[0];
                _ready = false;
                send(item.Text);
                _verbatim.RemoveAt(0);
                return [item];
            }

            if (_pending.Count == 0) return null;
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
