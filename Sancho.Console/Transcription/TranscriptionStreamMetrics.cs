namespace Sancho.Console.Transcription;

internal sealed class TranscriptionStreamMetrics
{
    private long _activeDecodes;

    internal long ActiveDecodes => Interlocked.Read(ref _activeDecodes);

    internal void DecodeActive() => Interlocked.Increment(ref _activeDecodes);
    internal void DecodeInactive() => Interlocked.Decrement(ref _activeDecodes);
}
