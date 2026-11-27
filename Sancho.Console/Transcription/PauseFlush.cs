namespace Sancho.Console.Transcription;

/// <summary>
/// The VAD operations the pause-edge flush needs. Abstracted so the flush
/// sequence can be exercised deterministically, without the native model.
/// </summary>
internal interface IVadPauseOperations
{
    void AcceptWaveform(float[] samples);
    bool IsSpeechDetected();
    void Flush();
    void Reset();
}

/// <summary>
/// The deterministic pause-edge flush sequence: feed the trailing VAD batch,
/// preserve an already-true speech flag, flush the VAD, decode the truncated
/// utterance, reset the detector and clear the per-stream buffers. Audio that
/// arrives after the press is never added here — the caller drops it.
/// </summary>
internal static class PauseFlush
{
    public static void Run(
        List<float> vadBatch,
        List<float> pending,
        ref bool hadSpeech,
        IVadPauseOperations vad,
        Action decodeReadySegments)
    {
        // A pause landing on a batch boundary leaves nothing to feed, but the
        // VAD may still hold a buffered segment that Flush() must close.
        if (vadBatch.Count > 0)
            vad.AcceptWaveform(vadBatch.ToArray());

        // Set true-only: the last batch can be silence even though earlier
        // speech is still in the pending buffer, and overwriting a true flag
        // here would drop the utterance at DecodeReadySegments' !hadSpeech skip.
        hadSpeech |= vad.IsSpeechDetected();

        vad.Flush();
        decodeReadySegments();
        vad.Reset();

        pending.Clear();
        vadBatch.Clear();
        hadSpeech = false;
    }
}
