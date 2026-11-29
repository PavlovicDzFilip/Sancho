namespace Sancho.Console.Orchestration;

/// <summary>
/// Serializes pending agent messages against the backend's Ready handshake.
/// Two ordered lanes: typed commits (one line → one message) drain ahead of
/// released spoken batches (one batch → one message) so a typed Enter never
/// waits for, or merges with, held speech.
/// </summary>
internal sealed class AgentInputQueue
{
    private readonly object _gate = new();
    private readonly List<QueuedSpeech[]> _commits = [];
    private readonly List<QueuedSpeech[]> _batches = [];
    private bool _ready;
    private bool _stopped;

    /// <summary>The pending lines in arrival order, commits and batches together.</summary>
    public QueuedSpeech[] Snapshot()
    {
        lock (_gate)
            return _commits.Concat(_batches)
                .SelectMany(batch => batch)
                .OrderBy(line => line.Sequence)
                .ToArray();
    }

    /// <summary>True once <see cref="Stop"/> has run; callers keep the draft instead of dropping it.</summary>
    public bool IsStopped { get { lock (_gate) return _stopped; } }

    /// <summary>Queues one typed commit (one line → one message). False when stopped.</summary>
    public bool EnqueueCommit(QueuedSpeech line)
    {
        lock (_gate)
        {
            if (_stopped)
                return false;
            _commits.Add([line]);
            return true;
        }
    }

    /// <summary>Queues one released spoken batch (all lines → one message). False when stopped.</summary>
    public bool EnqueueUtterances(IReadOnlyList<QueuedSpeech> batch)
    {
        lock (_gate)
        {
            if (_stopped)
                return false;
            _batches.Add([.. batch]);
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

            // Typed commits drain ahead of released spoken batches.
            var lane = _commits.Count > 0 ? _commits : _batches;
            if (lane.Count == 0) return null;

            var batch = lane[0];
            var text = string.Join(Environment.NewLine, batch.Select(line => line.Text));
            // Reserve before calling Send: a synchronous Ready callback must not
            // be overwritten, and rejected sends must leave the transcript intact.
            _ready = false;
            send(text);
            // Remove only after a successful Send, so a rejected send can retry
            // once the backend is ready again.
            lane.RemoveAt(0);
            return batch;
        }
    }
}
