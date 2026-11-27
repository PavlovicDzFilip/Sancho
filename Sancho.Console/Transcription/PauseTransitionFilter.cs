namespace Sancho.Console.Transcription;

/// <summary>What a transcription stream should do with the current chunk.</summary>
internal enum PauseChunkAction
{
    /// <summary>Running — feed the chunk to the VAD/decode path.</summary>
    Process,

    /// <summary>First chunk after the pause press — flush the in-progress utterance, then drop it.</summary>
    FlushAndDrop,

    /// <summary>Still paused — drop the chunk without touching any buffer.</summary>
    Drop,
}

/// <summary>
/// Per-stream pause-edge detector. It remembers whether the previous chunk was
/// paused, so exactly one chunk per pause press takes the flush path and every
/// later paused chunk is dropped. Resuming returns to processing immediately.
/// </summary>
internal sealed class PauseTransitionFilter
{
    private bool _wasPaused;

    public PauseChunkAction Next(bool paused)
    {
        if (!paused)
        {
            _wasPaused = false;
            return PauseChunkAction.Process;
        }

        if (!_wasPaused)
        {
            _wasPaused = true;
            return PauseChunkAction.FlushAndDrop;
        }

        return PauseChunkAction.Drop;
    }
}
