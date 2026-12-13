namespace Sancho.Console.Audio;

public sealed class AudioLevelMonitor
{
    private const double SilenceThreshold = 0.004;


    private const double RailSampleThreshold = 0.999;
    private const double ClippedSampleFraction = 0.01;


    private const long MaximumClipUpdateGapMilliseconds = 1_000;


    private static readonly TimeSpan SilenceWarnDelay = TimeSpan.FromSeconds(3);


    private static readonly TimeSpan ClippedWarnDelay = TimeSpan.FromSeconds(10);


    private const double DecayPerUpdate = 0.85;

    private readonly Func<long> _clock;
    private long _levelBits;
    private long _meanLevelBits;
    private long _silentSince = -1;
    private readonly Lock _clipGate = new();
    private long _clippedSince = -1;
    private long _lastClippedUpdate = -1;
    private int _seenSignal;


    public AudioLevelMonitor(Func<long>? clock = null)
    {
        _clock = clock ?? (() => Environment.TickCount64);
    }


    public double Level =>
        BitConverter.Int64BitsToDouble(Interlocked.Read(ref _levelBits));


    public bool HasSeenSignal => Volatile.Read(ref _seenSignal) != 0;


    public double MeanLevel =>
        BitConverter.Int64BitsToDouble(Interlocked.Read(ref _meanLevelBits));


    public bool IsSilent
    {
        get
        {
            var since = Interlocked.Read(ref _silentSince);
            return since >= 0 && _clock() - since > SilenceWarnDelay.TotalMilliseconds;
        }
    }


    public bool IsClipped
    {
        get
        {
            lock (_clipGate)
            {
                var now = _clock();
                return _clippedSince >= 0 && now - _clippedSince > ClippedWarnDelay.TotalMilliseconds
                                          && now - _lastClippedUpdate <= MaximumClipUpdateGapMilliseconds;
            }
        }
    }


    public void Update(byte[] chunk)
    {
        var peak = 0d;
        var sum = 0d;
        var count = 0;
        var railSamples = 0;
        for (var i = 0; i + 1 < chunk.Length; i += 2)
        {
            var sample = Math.Abs((int)(short)(chunk[i] | chunk[i + 1] << 8)) / 32768d;
            sum += sample;
            if (sample >= RailSampleThreshold) railSamples++;
            count++;
            if (sample > peak)
                peak = sample;
        }

        var level = Math.Max(peak, Level * DecayPerUpdate);
        Interlocked.Exchange(ref _levelBits, BitConverter.DoubleToInt64Bits(level));

        if (count > 0)
        {
            var meanLevel = Math.Max(sum / count, MeanLevel * DecayPerUpdate);
            Interlocked.Exchange(ref _meanLevelBits, BitConverter.DoubleToInt64Bits(meanLevel));
        }

        if (level < SilenceThreshold)
        {
            if (Interlocked.Read(ref _silentSince) < 0)
                Interlocked.Exchange(ref _silentSince, _clock());
        }
        else
        {
            Interlocked.Exchange(ref _silentSince, -1);
            Volatile.Write(ref _seenSignal, 1);
        }

        var clipping = count > 0 && (double)railSamples / count >= ClippedSampleFraction;
        var now = clipping ? _clock() : 0;

        lock (_clipGate)
        {
            if (clipping)
            {
                if (_clippedSince < 0 || now - _lastClippedUpdate > MaximumClipUpdateGapMilliseconds)
                    _clippedSince = now;
                _lastClippedUpdate = now;
            }
            else
            {
                _clippedSince = -1;
                _lastClippedUpdate = -1;
            }
        }
    }
}