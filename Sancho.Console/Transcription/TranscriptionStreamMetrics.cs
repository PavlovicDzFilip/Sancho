using System.Diagnostics;

namespace Sancho.Console.Transcription;

/// <summary>Thread-safe counters for one agent's physical transcription stream.</summary>
internal sealed class TranscriptionStreamMetrics
{
    private long _chunksReceived;
    private long _decodesAttempted;
    private long _decodesCompleted;
    private long _decodeTicks;
    private long _lockWaitTicks;
    private long _droppedChunks;
    private long _queuedChunks;
    private long _activeDecodes;

    internal long ChunksReceived => Interlocked.Read(ref _chunksReceived);
    internal long DecodesAttempted => Interlocked.Read(ref _decodesAttempted);
    internal long DecodesCompleted => Interlocked.Read(ref _decodesCompleted);
    internal long DroppedChunks => Interlocked.Read(ref _droppedChunks);
    internal long QueuedChunks => Interlocked.Read(ref _queuedChunks);
    internal long ActiveDecodes => Interlocked.Read(ref _activeDecodes);
    internal TimeSpan DecodeTime => TimeSpan.FromSeconds((double)Interlocked.Read(ref _decodeTicks) / Stopwatch.Frequency);
    internal TimeSpan LockWaitTime => TimeSpan.FromSeconds((double)Interlocked.Read(ref _lockWaitTicks) / Stopwatch.Frequency);

    internal void ChunkReceived() => Interlocked.Increment(ref _chunksReceived);
    internal void DecodeStarted() => Interlocked.Increment(ref _decodesAttempted);
    internal void DecodeCompleted(TimeSpan elapsed)
    {
        Interlocked.Increment(ref _decodesCompleted);
        Interlocked.Add(ref _decodeTicks, (long)(elapsed.TotalSeconds * Stopwatch.Frequency));
    }

    internal void LockAcquired(TimeSpan elapsed)
        => Interlocked.Add(ref _lockWaitTicks, (long)(elapsed.TotalSeconds * Stopwatch.Frequency));

    internal void AddDroppedChunks(long count = 1) => Interlocked.Add(ref _droppedChunks, count);
    internal void ChunkQueued() => Interlocked.Increment(ref _queuedChunks);
    internal void ChunkConsumed() => Interlocked.Decrement(ref _queuedChunks);
    internal void DecodeActive() => Interlocked.Increment(ref _activeDecodes);
    internal void DecodeInactive() => Interlocked.Decrement(ref _activeDecodes);
}
