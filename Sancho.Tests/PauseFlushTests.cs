using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

public class PauseFlushTests
{
    private sealed class FakeVad(List<string> calls, bool speech) : IVadPauseOperations
    {
        public int AcceptCount { get; private set; }
        public float[]? LastAccepted { get; private set; }

        public void AcceptWaveform(float[] samples)
        {
            calls.Add("accept");
            AcceptCount++;
            LastAccepted = samples;
        }

        public bool IsSpeechDetected()
        {
            calls.Add("speech");
            return speech;
        }

        public void Flush() => calls.Add("flush");
        public void Reset() => calls.Add("reset");
    }

    [Fact]
    public void FlushFeedsTrailingBatchAndDecodesInOrder()
    {
        var calls = new List<string>();
        var vad = new FakeVad(calls, speech: true);
        var vadBatch = new List<float> { 0.1f, 0.2f };
        var pending = new List<float> { 1f, 2f };
        var hadSpeech = false;

        PauseFlush.Run(vadBatch, pending, ref hadSpeech, vad, () =>
        {
            calls.Add("decode");
            // Speech is detected before the VAD is flushed, and decode runs
            // after the flush but before reset.
            Assert.Equal(new[] { "accept", "speech", "flush", "decode" }, calls);
        });

        Assert.Equal(new[] { "accept", "speech", "flush", "decode", "reset" }, calls);
        Assert.Equal(1, vad.AcceptCount);
        Assert.Equal(new[] { 0.1f, 0.2f }, vad.LastAccepted!);
        Assert.Empty(vadBatch);
        Assert.Empty(pending);
        Assert.False(hadSpeech);
    }

    [Fact]
    public void AlreadyTrueSpeechFlagSurvivesASilentTrailingBatch()
    {
        // S1: the last full 500 ms batch can be silence even though earlier
        // speech is still in the pending buffer. A true flag must not be
        // overwritten, or DecodeReadySegments would drop the utterance.
        var calls = new List<string>();
        var vad = new FakeVad(calls, speech: false);
        var vadBatch = new List<float> { 0.1f };
        var pending = new List<float> { 1f };
        var hadSpeech = true;
        var hadSpeechAtDecode = false;

        PauseFlush.Run(vadBatch, pending, ref hadSpeech, vad, () => hadSpeechAtDecode = hadSpeech);

        Assert.True(hadSpeechAtDecode);
        Assert.False(hadSpeech);
    }

    [Fact]
    public void SpeechDetectedAtTheEdgeSetsTheFlagBeforeDecode()
    {
        var calls = new List<string>();
        var vad = new FakeVad(calls, speech: true);
        var hadSpeech = false;
        var hadSpeechAtDecode = false;

        PauseFlush.Run(
            new List<float> { 0.3f }, new List<float> { 1f }, ref hadSpeech, vad,
            () => hadSpeechAtDecode = hadSpeech);

        Assert.True(hadSpeechAtDecode);
        Assert.False(hadSpeech);
    }

    [Fact]
    public void EmptyTrailingBatchSkipsAcceptButStillFlushesAndResets()
    {
        var calls = new List<string>();
        var vad = new FakeVad(calls, speech: false);
        var hadSpeech = false;

        PauseFlush.Run(new List<float>(), new List<float> { 1f }, ref hadSpeech, vad, () => calls.Add("decode"));

        Assert.Equal(0, vad.AcceptCount);
        Assert.Contains("flush", calls);
        Assert.Contains("reset", calls);
        Assert.Equal(new[] { "speech", "flush", "decode", "reset" }, calls);
    }
}
