using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

public class PausePipelineTests
{
    [Fact]
    public void OnePauseStretchFlushesExactlyOnceAndDropsEveryLaterChunk()
    {
        var filter = new PauseTransitionFilter();
        var vadBatch = new List<float>();
        var pending = new List<float>();
        var hadSpeech = false;
        var decodeCount = 0;
        var vad = new CountingVad();
        Action decode = () => decodeCount++;

        PauseChunkAction Ingest(bool paused, float sample)
        {
            var action = filter.Next(paused);
            switch (action)
            {
                case PauseChunkAction.Process:
                    pending.Add(sample);
                    vadBatch.Add(sample);
                    break;
                case PauseChunkAction.FlushAndDrop:
                    PauseFlush.Run(vadBatch, pending, ref hadSpeech, vad, decode);
                    break;
            }

            return action;
        }

        Assert.Equal(PauseChunkAction.Process, Ingest(false, 1));
        Assert.Equal(PauseChunkAction.Process, Ingest(false, 2));
        Assert.Equal(PauseChunkAction.FlushAndDrop, Ingest(true, 3)); // pause edge
        Assert.Equal(PauseChunkAction.Drop, Ingest(true, 4));
        Assert.Equal(PauseChunkAction.Drop, Ingest(true, 5));

        Assert.Equal(1, decodeCount);
        Assert.Equal(1, vad.FlushCount);
        Assert.Empty(pending);
        Assert.Empty(vadBatch);

        // Resume processes live audio again.
        Assert.Equal(PauseChunkAction.Process, Ingest(false, 6));
        Assert.Single(pending);

        // A second pause stretch flushes exactly once more, never twice.
        Assert.Equal(PauseChunkAction.FlushAndDrop, Ingest(true, 7));
        Assert.Equal(PauseChunkAction.Drop, Ingest(true, 8));
        Assert.Equal(2, decodeCount);
        Assert.Equal(2, vad.FlushCount);
    }

    private sealed class CountingVad : IVadPauseOperations
    {
        public int FlushCount { get; private set; }
        public void AcceptWaveform(float[] samples) { }
        public bool IsSpeechDetected() => false;
        public void Flush() => FlushCount++;
        public void Reset() { }
    }
}
