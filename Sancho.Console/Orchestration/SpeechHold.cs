namespace Sancho.Console.Orchestration;

internal sealed class SpeechHold
{
    internal static readonly TimeSpan QuietPeriod = TimeSpan.FromSeconds(4);
    private readonly List<QueuedItem.Speech> _lines = [];
    private readonly Dictionary<bool, (StreamActivity Activity, long EndedAt)> _streams = [];

    private enum StreamActivity
    {
        Speaking,
        Decoding,
        Quiet
    }

    internal int Count => _lines.Count;
    internal void SpeechDetected(bool fromMic) => _streams[fromMic] = (StreamActivity.Speaking, 0);
    internal void Decoding(bool fromMic, long now) => _streams[fromMic] = (StreamActivity.Decoding, now);
    internal void Completed(bool fromMic, long now) => Finish(fromMic, now);
    internal void CandidateDropped(bool fromMic, long now) => Finish(fromMic, now);

    internal void Add(string text, bool fromMic, long now)
    {
        if (!_streams.ContainsKey(fromMic)) _streams[fromMic] = (StreamActivity.Quiet, now);
        _lines.Add(new QueuedItem.Speech(text, fromMic));
    }

    internal bool IsOpen(bool fromMic) =>
        _streams.TryGetValue(fromMic, out var state) && state.Activity != StreamActivity.Quiet;

    internal bool IsDue(bool fromMic, long now) => _streams.TryGetValue(fromMic, out var state)
                                                   && state.Activity == StreamActivity.Quiet && now - state.EndedAt >=
                                                   (long)QuietPeriod.TotalMilliseconds;

    internal QueuedItem.Speech[] Snapshot() => [.. _lines];
    internal QueuedItem.Speech[] For(bool fromMic) => [.. _lines.Where(line => line.FromMic == fromMic)];
    internal void Remove(bool fromMic) => _lines.RemoveAll(line => line.FromMic == fromMic);

    internal bool RemoveOldest()
    {
        if (_lines.Count == 0) return false;
        _lines.RemoveAt(0);
        return true;
    }

    private void Finish(bool fromMic, long now)
    {
        var endedAt = _streams.TryGetValue(fromMic, out var state) && state.Activity == StreamActivity.Decoding
            ? state.EndedAt
            : now;
        _streams[fromMic] = (StreamActivity.Quiet, endedAt);
    }
}