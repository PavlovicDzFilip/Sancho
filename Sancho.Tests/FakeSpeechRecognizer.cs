using Sancho.Audio;
using Sancho.Speech;

namespace Sancho.Tests;

// A recognizer the tests drive by hand: any frame with a nonzero sample counts as speech, with no VAD delay, and Transcribe returns the
// scripted texts in order.
internal sealed class FakeSpeechRecognizer : ISpeechRecognizer
{
    private readonly Dictionary<Input, bool> _speaking = [];
    private readonly Queue<string> _scripts = new();

    public FakeSpeechRecognizer(params string[] texts) => _scripts = new Queue<string>(texts);

    public Func<float[], string>? OnTranscribe { get; set; }

    public List<float[]> Audio { get; } = [];

    public int TranscribeCount { get; private set; }

    public int ResetCount { get; private set; }

    public bool IsDisposed { get; private set; }

    public SpeechChange? Detect(Input input, AudioFrame frame)
    {
        var speaking = frame.Samples.Any(sample => sample != 0);
        if (speaking == _speaking.GetValueOrDefault(input))
        {
            return null;
        }

        _speaking[input] = speaking;
        return new SpeechChange(speaking, frame.Timestamp);
    }

    public void Reset(Input input)
    {
        _speaking.Remove(input);
        ResetCount++;
    }

    public string Transcribe(float[] samples)
    {
        TranscribeCount++;
        Audio.Add(samples);
        return OnTranscribe?.Invoke(samples) ?? (_scripts.Count > 0 ? _scripts.Dequeue() : "");
    }

    public void Dispose() => IsDisposed = true;
}
