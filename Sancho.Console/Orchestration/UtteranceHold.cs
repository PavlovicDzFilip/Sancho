namespace Sancho.Console.Orchestration;

/// <summary>
/// Decides when the user has finished speaking: each stream accumulates its
/// finalized utterances and becomes due once the stream has been closed for
/// <see cref="SilenceMilliseconds"/> with no utterance open. Pure leaf — the
/// caller supplies "now" from the existing clock seam; it owns no timer,
/// logger, display or I/O.
/// </summary>
internal sealed class UtteranceHold
{
    /// <summary>Silence after the end of speech before a stream's batch is due.</summary>
    internal const long SilenceMilliseconds = 4_000;

    private sealed class StreamState
    {
        public bool UtteranceOpen;
        public long? SpeechEndedAt;
    }

    private readonly object _gate = new();
    private readonly List<QueuedSpeech> _lines = [];
    private readonly StreamState _mic = new();
    private readonly StreamState _others = new();
    private bool _closed;

    private StreamState Stream(bool fromMic) => fromMic ? _mic : _others;

    private bool HasLines(bool fromMic) => _lines.Any(line => line.FromMic == fromMic);

    private static void CloseStream(StreamState stream, long now)
    {
        stream.UtteranceOpen = false;
        stream.SpeechEndedAt ??= now;
    }

    /// <summary>
    /// A finalized line from <paramref name="fromMic"/>'s stream. Closes the
    /// utterance; when no <see cref="NoteSpeechEnded"/> preceded it, the
    /// terminal time becomes the end-of-speech fallback. Returns false (and
    /// appends nothing) once the hold is closed.
    /// </summary>
    internal bool Accept(QueuedSpeech line, long now)
    {
        lock (_gate)
        {
            if (_closed)
                return false;
            _lines.Add(line);
            CloseStream(Stream(line.FromMic), now);
            return true;
        }
    }

    /// <summary>Speech began on a stream: its older end time no longer applies.</summary>
    internal void NoteSpeechStarted(bool fromMic)
    {
        lock (_gate)
        {
            if (_closed)
                return;
            var stream = Stream(fromMic);
            stream.UtteranceOpen = true;
            stream.SpeechEndedAt = null;
        }
    }

    /// <summary>The VAD closed the segment: this is when the silence starts.</summary>
    internal void NoteSpeechEnded(bool fromMic, long now)
    {
        lock (_gate)
        {
            if (_closed)
                return;
            var stream = Stream(fromMic);
            stream.UtteranceOpen = true;
            stream.SpeechEndedAt = now;
        }
    }

    /// <summary>A candidate was dropped as noise — the utterance is closed, no line is added.</summary>
    internal void NoteUtteranceDropped(bool fromMic, long now)
    {
        lock (_gate)
        {
            if (_closed)
                return;
            CloseStream(Stream(fromMic), now);
        }
    }

    /// <summary>
    /// The due batch for <paramref name="fromMic"/>, or null. Never removes
    /// lines — <see cref="CommitDue"/> removes only what was actually sent.
    /// </summary>
    internal QueuedSpeech[]? PeekDue(bool fromMic, long now)
    {
        lock (_gate)
        {
            if (_closed)
                return null;
            var stream = Stream(fromMic);
            if (stream.UtteranceOpen || stream.SpeechEndedAt is not { } ended)
                return null;
            if (now - ended < SilenceMilliseconds)
                return null;
            var lines = _lines.Where(line => line.FromMic == fromMic).ToArray();
            return lines.Length == 0 ? null : lines;
        }
    }

    /// <summary>Removes only the lines of the batch that was sent; newer accepts survive.</summary>
    internal void CommitDue(bool fromMic, IReadOnlyList<QueuedSpeech> sent)
    {
        lock (_gate)
        {
            var sentSequences = sent.Select(line => line.Sequence).ToHashSet();
            _lines.RemoveAll(line => line.FromMic == fromMic && sentSequences.Contains(line.Sequence));
        }
    }

    /// <summary>The earliest moment a waiting stream will be due, or null while open/closed/empty.</summary>
    internal long? NextDeadline
    {
        get
        {
            lock (_gate)
            {
                if (_closed)
                    return null;
                long? earliest = null;
                if (!_mic.UtteranceOpen && _mic.SpeechEndedAt is { } micEnded && HasLines(true))
                    earliest = micEnded + SilenceMilliseconds;
                if (!_others.UtteranceOpen && _others.SpeechEndedAt is { } othersEnded && HasLines(false))
                {
                    var deadline = othersEnded + SilenceMilliseconds;
                    if (earliest is null || deadline < earliest)
                        earliest = deadline;
                }

                return earliest;
            }
        }
    }

    /// <summary>
    /// The held lines in arrival order (still returned after <see cref="Close"/>).
    /// Appends are serialized and the funnel's <c>Sequence</c> is monotonic, so
    /// the list is already sequence-ordered; the pending view sorts the merged
    /// hold ∪ queue union.
    /// </summary>
    internal QueuedSpeech[] Snapshot()
    {
        lock (_gate) return [.. _lines];
    }

    /// <summary>No further accepts, peeks or deadlines; the snapshot stays visible.</summary>
    internal void Close()
    {
        lock (_gate) _closed = true;
    }

    internal bool IsClosed
    {
        get { lock (_gate) return _closed; }
    }
}
