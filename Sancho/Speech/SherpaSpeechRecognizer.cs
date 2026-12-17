using Sancho.Audio;
using SherpaOnnx;

namespace Sancho.Speech;

internal sealed class SherpaSpeechRecognizer : ISpeechRecognizer
{
    private const int WindowSize = 512;

    private const float MinSpeechDuration = 0.25f;

    private const float MinSilenceDuration = 0.1f;

    private const int MinSpeechSamples = (int)(MinSpeechDuration * AudioFrame.SampleRate);

    private const int MinSilenceSamples = (int)(MinSilenceDuration * AudioFrame.SampleRate);

    private const int VadBufferSeconds = 30;

    private readonly Dictionary<Input, VoiceActivityDetector> _detectors;
    private readonly Dictionary<Input, bool> _speaking = [];
    private readonly OfflineRecognizer _recognizer;
    private readonly long _timestampFrequency;

    public SherpaSpeechRecognizer(SpeechModelFiles files, long timestampFrequency)
    {
        // sherpa-onnx's native code doesn't fail cleanly on a missing file, so all four are checked before anything is created.
        foreach (var path in new[] { files.Encoder, files.Decoder, files.Tokens, files.Vad })
        {
            if (!File.Exists(path))
            {
                throw new FileNotFoundException("A speech model file is missing.", path);
            }
        }

        _timestampFrequency = timestampFrequency;

        var vadConfig = new VadModelConfig();
        vadConfig.SileroVad.Model = files.Vad;
        vadConfig.SileroVad.Threshold = 0.6f;

        // The Transcriber cuts Utterances at about a second of silence itself, so the VAD only needs to say quickly when speech stops.
        vadConfig.SileroVad.MinSilenceDuration = MinSilenceDuration;
        vadConfig.SileroVad.MinSpeechDuration = MinSpeechDuration;
        vadConfig.SileroVad.MaxSpeechDuration = 20f;
        vadConfig.SileroVad.WindowSize = WindowSize;
        vadConfig.SampleRate = AudioFrame.SampleRate;
        vadConfig.NumThreads = 1;
        _detectors = new Dictionary<Input, VoiceActivityDetector>
        {
            [Input.Me] = new(vadConfig, VadBufferSeconds),
            [Input.Others] = new(vadConfig, VadBufferSeconds),
        };

        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = AudioFrame.SampleRate;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Whisper.Encoder = files.Encoder;
        config.ModelConfig.Whisper.Decoder = files.Decoder;
        config.ModelConfig.Whisper.Language = "";
        config.ModelConfig.Whisper.Task = "transcribe";
        config.ModelConfig.Tokens = files.Tokens;
        config.ModelConfig.Provider = "cpu";
        config.ModelConfig.NumThreads = 4;
        config.DecodingMethod = "greedy_search";
        _recognizer = new OfflineRecognizer(config);
    }

    public SpeechChange? Detect(Input input, AudioFrame frame)
    {
        var detector = _detectors[input];
        detector.AcceptWaveform(frame.Samples);

        // The Transcriber keeps its own audio, so the segments the VAD has finished are dropped here.
        while (!detector.IsEmpty())
        {
            detector.Pop();
        }

        var speaking = detector.IsSpeechDetected();
        if (speaking == _speaking.GetValueOrDefault(input))
        {
            return null;
        }

        _speaking[input] = speaking;
        var frameEnd = frame.Timestamp + Ticks(AudioFrame.Length);

        // The VAD reports speech only once it has lasted MinSpeechDuration plus two windows, and keeps reporting it for MinSilenceDuration
        // after it stops, so the times are moved back by those amounts.
        return speaking
            ? new SpeechChange(true, frameEnd - Ticks(2 * WindowSize + MinSpeechSamples))
            : new SpeechChange(false, frameEnd - Ticks(MinSilenceSamples));
    }

    public void Reset(Input input)
    {
        _detectors[input].Reset();
        _speaking.Remove(input);
    }

    public string Transcribe(float[] samples)
    {
        using var stream = _recognizer.CreateStream();
        stream.AcceptWaveform(AudioFrame.SampleRate, samples);
        _recognizer.Decode(stream);
        return stream.Result.Text;
    }

    public void Dispose()
    {
        foreach (var detector in _detectors.Values)
        {
            detector.Dispose();
        }

        _recognizer.Dispose();
    }

    private long Ticks(long samples) => samples * _timestampFrequency / AudioFrame.SampleRate;
}
