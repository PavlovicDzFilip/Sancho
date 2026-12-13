using System.Threading.Channels;

namespace Sancho.Console.Audio;

public sealed class StreamMute
{
    internal const int FlushBytes = 144_000;

    private readonly Lock _gate = new();
    private int _flushRemainingBytes;
    private bool _muted;


    public bool IsMuted
    {
        get
        {
            lock (_gate)
                return _muted;
        }
    }


    public void Toggle()
    {
        lock (_gate)
        {
            _muted = !_muted;
            if (_muted)
                _flushRemainingBytes = FlushBytes;
        }
    }


    internal bool Forward(byte[] chunk, ChannelWriter<byte[]> writer)
    {
        byte[]? silence = null;
        bool muted;

        lock (_gate)
        {
            muted = _muted;
            if (muted)
            {
                var length = Math.Min(chunk.Length, _flushRemainingBytes) & ~1;
                if (length > 0)
                {
                    silence = new byte[length];
                    _flushRemainingBytes -= length;
                }
            }
            else if (_flushRemainingBytes > 0)
            {
                silence = new byte[_flushRemainingBytes];
                _flushRemainingBytes = 0;
            }
        }

        var forwarded = true;
        if (silence is not null)
            forwarded = writer.TryWrite(silence);
        if (!muted)
            forwarded &= writer.TryWrite(chunk);
        return forwarded;
    }
}