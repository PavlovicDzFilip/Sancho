namespace Sancho.Console.Orchestration;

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

internal sealed class AgentInputQueue
{
    internal const int SpeechCapacity = 100;
    private readonly Lock _gate = new();
    private readonly List<QueuedItem> _pending = [];
    private readonly List<QueuedItem> _verbatim = [];
    private bool _ready;
    private bool _stopped;

    internal QueuedItem[] Snapshot()
    {
        lock (_gate) return [.. _verbatim, .. _pending];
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
            }
        }
    }

    internal void Stop()
    {
        lock (_gate)
        {
            _stopped = true;
            _ready = false;
        }
    }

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

    internal bool IsReady
    {
        get
        {
            lock (_gate) return _ready && !_stopped;
        }
    }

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
