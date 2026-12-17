namespace Sancho.Audio;

// 32 ms of 16 kHz mono audio, with samples from -1 to 1. Timestamp is the TimeProvider timestamp of the first sample, on the clock that
// both inputs share. Level is the magnitude of the loudest sample, from 0 to 1.
internal sealed record AudioFrame(long Timestamp, float[] Samples, float Level)
{
    public const int SampleRate = 16000;

    public const int Length = 512;
}
