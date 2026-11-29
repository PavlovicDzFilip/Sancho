using System.Threading.Channels;

namespace Sancho.Console.Audio;

/// <summary>
/// Owns the process-wide microphone mute state and gates every captured
/// microphone chunk. While muted the first few seconds are replaced with
/// digital silence — enough to close the silero VAD's in-progress utterance —
/// and everything after that is discarded, so nothing captured after the press
/// is transcribed. Capture keeps running; the system-audio stream is never
/// gated. Thread-safe: capture threads call <see cref="Forward"/> and the key
/// reader calls <see cref="Toggle"/>.
/// </summary>
public sealed class MicrophoneMute
{
    /// <summary>
    /// Three seconds of PCM16 mono at 24 kHz (24,000 samples/s × 2 bytes × 3 s),
    /// measured in bytes so irregular capture reads still sum to the full gap.
    /// Verified against the real silero pipeline: two seconds of silence did not
    /// reliably close the open segment (its 1.5 s <c>MinSilenceDuration</c> plus
    /// decay and 500 ms batching), three seconds does.
    /// </summary>
    internal const int FlushBytes = 144_000;

    private readonly object _gate = new();
    private int _flushRemainingBytes;
    private bool _muted;

    /// <summary>True while captured microphone audio is being suppressed.</summary>
    public bool IsMuted
    {
        get
        {
            lock (_gate)
                return _muted;
        }
    }

    /// <summary>Flips the mute state. Repeat suppression belongs to the key reader, not here.</summary>
    public void Toggle()
    {
        lock (_gate)
        {
            _muted = !_muted;
            if (_muted)
                _flushRemainingBytes = FlushBytes;
        }
    }

    /// <summary>
    /// Gates one captured chunk. Returns whether the writes it attempted
    /// succeeded (false means the channel was full or completed).
    /// </summary>
    internal bool Forward(byte[] chunk, ChannelWriter<byte[]> writer, AudioLevelMonitor? meter)
    {
        byte[]? silence = null;
        bool muted;

        lock (_gate)
        {
            muted = _muted;
            if (muted)
            {
                // Emit part of the silence budget, then discard the capture.
                var length = Math.Min(chunk.Length, _flushRemainingBytes) & ~1;
                if (length > 0)
                {
                    silence = new byte[length];
                    _flushRemainingBytes -= length;
                }
            }
            else if (_flushRemainingBytes > 0)
            {
                // Fast unmute: finish the gap first so pre- and post-mute speech
                // stay separate, then forward the captured chunk unchanged.
                silence = new byte[_flushRemainingBytes];
                _flushRemainingBytes = 0;
            }
        }

        var forwarded = true;
        if (silence is not null)
            forwarded = writer.TryWrite(silence);
        if (!muted)
            forwarded &= ForwardLive(chunk, writer, meter);
        return forwarded;
    }

    /// <summary>
    /// Feeds the stream's level tracker and writes a live chunk. Also the
    /// unmuted path for streams that are never gated (system audio).
    /// </summary>
    internal static bool ForwardLive(byte[] chunk, ChannelWriter<byte[]> writer, AudioLevelMonitor? meter)
    {
        meter?.Update(chunk);
        return writer.TryWrite(chunk);
    }
}
