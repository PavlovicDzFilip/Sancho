namespace Sancho.Console.Orchestration;

/// <summary>One queued item; typed input is always the user's own stream.</summary>
internal abstract record QueuedItem(string Text)
{
    internal abstract bool FromMic { get; }

    internal sealed record Speech(string Value, bool IsMic) : QueuedItem(Value)
    {
        internal override bool FromMic => IsMic;
    }

    internal sealed record Typed(string Value) : QueuedItem(Value)
    {
        internal override bool FromMic => true;
    }
}

internal enum SpeechEnqueueResult
{
    Accepted,
    DroppedOldestSpeech,
    Refused,
}

/// <summary>Serializes one agent's queued speech and verbatim lanes against Ready.</summary>
internal sealed class AgentInputQueue
{
    internal const int SpeechCapacity = 100;
    private readonly object _gate = new();
    private readonly List<QueuedItem> _pending = [];
    private readonly List<QueuedItem> _verbatim = [];
    private bool _ready;
    private bool _stopped;
    private bool _reportedFull;

    internal QueuedItem[] Snapshot() { lock (_gate) return [.. _verbatim, .. _pending]; }

    // Kept during the P2 migration so unchanged P1 tests and callers retain
    // their established enqueue contract while the production funnel moves to
    // the explicit speech/typed APIs.
    internal bool Add(string sentence) => AddSpeech(sentence, fromMic: true) != SpeechEnqueueResult.Refused;
    internal bool Add(string sentence, bool fromMic) => AddSpeech(sentence, fromMic) != SpeechEnqueueResult.Refused;

    internal SpeechEnqueueResult AddSpeech(string sentence, bool fromMic)
    {
        lock (_gate)
        {
            if (_stopped)
                return SpeechEnqueueResult.Refused;

            var result = SpeechEnqueueResult.Accepted;
            var speechCount = _pending.Count(item => item is QueuedItem.Speech);
            if (speechCount >= SpeechCapacity)
            {
                var oldestSpeech = _pending.FindIndex(item => item is QueuedItem.Speech);
                if (oldestSpeech >= 0)
                {
                    _pending.RemoveAt(oldestSpeech);
                    if (!_reportedFull)
                    {
                        result = SpeechEnqueueResult.DroppedOldestSpeech;
                        _reportedFull = true;
                    }
                }
            }

            _pending.Add(new QueuedItem.Speech(sentence, fromMic));
            return result;
        }
    }

    internal bool AddTyped(string text) => Enqueue(_pending, new QueuedItem.Typed(text));

    internal bool AddVerbatim(string message) => Enqueue(_verbatim, new QueuedItem.Typed(message));

    private bool Enqueue(List<QueuedItem> lane, QueuedItem item)
    {
        lock (_gate)
        {
            if (_stopped)
                return false;
            lane.Add(item);
            return true;
        }
    }

    internal void MarkReady()
    {
        lock (_gate)
        {
            if (!_stopped)
            {
                _ready = true;
                _reportedFull = false;
            }
        }
    }

    internal void Stop() { lock (_gate) { _stopped = true; _ready = false; } }

    internal QueuedItem[]? TrySend(Action<string> send)
    {
        lock (_gate)
        {
            if (!_ready || _stopped)
                return null;

            if (_verbatim.Count > 0)
            {
                var item = _verbatim[0];
                _ready = false;
                send(item.Text);
                _verbatim.RemoveAt(0);
                return [item];
            }

            if (_pending.Count == 0)
                return null;

            var batch = _pending.ToArray();
            var text = string.Join(Environment.NewLine, batch.Select(item => item.Text));
            _ready = false;
            send(text);
            _pending.Clear();
            return batch;
        }
    }

    internal bool IsReady { get { lock (_gate) return _ready && !_stopped; } }

    internal QueuedItem[]? TrySendTyped(Action<string> send)
    {
        lock (_gate)
        {
            if (!_ready || _stopped) return null;
            var lane = _verbatim.Count > 0 ? _verbatim : _pending;
            var index = lane.FindIndex(item => item is QueuedItem.Typed);
            if (index < 0) return null;
            var item = lane[index];
            _ready = false;
            send(item.Text);
            lane.RemoveAt(index);
            return [item];
        }
    }

    internal bool TrySendSpeech(QueuedItem.Speech[] batch, Action<string> send)
    {
        lock (_gate)
        {
            if (!_ready || _stopped || batch.Length == 0) return false;
            _ready = false;
            send(string.Join(Environment.NewLine, batch.Select(item => item.Text)));
            return true;
        }
    }
}
