using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using Sancho.Audio;

namespace Sancho.Speech;

// Turns both inputs' frames into Utterances: cuts speech synchronously on the capture threads, then decodes the closed Utterances one at a
// time on the thread pool.
internal sealed partial class Transcriber(IMainThread mainThread, TimeProvider time, ILogger<Transcriber> logger) : IDisposable
{
    private const int FrameSamples = 400;

    private const int HopSamples = 160;

    private const double MinFrameLevelDb = -40.0;

    private const double LevelFloor = 1e-12;

    private const int WindowSamples = 448000;

    private const int OverlapSamples = 16000;

    private const int StepSamples = WindowSamples - OverlapSamples;

    private const float QuietPeak = 0.01f;

    private readonly Lock _lock = new();
    private readonly Dictionary<Input, InputState> _states = new()
    {
        [Input.Me] = new(),
        [Input.Others] = new(),
    };
    private readonly long _frameTicks = AudioFrame.Length * time.TimestampFrequency / AudioFrame.SampleRate;
    private readonly long _preRollTicks = time.TimestampFrequency / 2;
    private readonly long _rollingTicks = time.TimestampFrequency;
    private readonly long _postRollTicks = time.TimestampFrequency / 4;
    private readonly long _pauseTicks = time.TimestampFrequency;
    private readonly long _minSpeechTicks = time.TimestampFrequency / 4;
    private readonly long _stuckTicks = time.TimestampFrequency;
    private ISpeechRecognizer? _recognizer;
    private Task _decoding = Task.CompletedTask;
    private bool _loadStarted;
    private volatile bool _disposed;
    private ModelDownload? _download;
    private string? _problem;

    public event Action<Input, long>? SpeechStarted;

    public event Action<Input, long>? SpeechEnded;

    public event Action<Utterance>? Transcribed;

    public ModelDownload? Download
    {
        get => Volatile.Read(ref _download);
        private set => Volatile.Write(ref _download, value);
    }

    public string? Problem
    {
        get => Volatile.Read(ref _problem);
        private set => Volatile.Write(ref _problem, value);
    }

    internal Task Decoding
    {
        get
        {
            lock (_lock)
            {
                return _decoding;
            }
        }
    }

    // Runs on a capture thread, so it must stay quick. Frames are ignored before Start and after Dispose.
    public void Accept(Input input, AudioFrame frame)
    {
        lock (_lock)
        {
            if (_disposed || _recognizer is null)
            {
                return;
            }

            var state = _states[input];
            state.Buffer.Add(frame);
            state.LastFrameEnd = frame.Timestamp + _frameTicks;
            var change = _recognizer.Detect(input, frame);
            if (state.Open is null)
            {
                KeepRecent(state, frame.Timestamp);
            }

            if (change is { } speech)
            {
                if (speech.Started)
                {
                    HandleStarted(input, state, speech.Timestamp);
                }
                else
                {
                    HandleEnded(state, speech.Timestamp);
                }
            }

            // Silero's VAD has hysteresis and can stay in speech on steady background sound. A full second of quiet frames while the
            // recognizer still says speech ends the Utterance at the last loud frame and resets the VAD.
            if (state.Open is { HasEnded: false } inSpeech)
            {
                var frameEnd = frame.Timestamp + _frameTicks;
                if (frame.Level >= QuietPeak)
                {
                    state.QuietSince = null;
                    state.LastLoudEnd = frameEnd;
                }
                else
                {
                    state.QuietSince ??= frame.Timestamp;
                    if (frameEnd - state.QuietSince.Value >= _stuckTicks)
                    {
                        HandleEnded(state, Math.Max(state.LastLoudEnd, inSpeech.StartedAt));
                        _recognizer.Reset(input);
                    }
                }
            }

            if (state.Open is { HasEnded: true } open && frame.Timestamp >= open.EndedAt + _pauseTicks)
            {
                Close(input, open, open.EndedAt, raiseSignal: true);
            }
        }
    }

    public void Start(ISpeechRecognizer recognizer)
    {
        lock (_lock)
        {
            if (!_disposed)
            {
                _recognizer = recognizer;
            }
        }
    }

    public async Task LoadAsync(
        SpeechModels models, string model, Func<SpeechModelFiles, ISpeechRecognizer> create, CancellationToken cancellationToken)
    {
        lock (_lock)
        {
            if (_loadStarted)
            {
                return;
            }

            _loadStarted = true;
        }

        try
        {
            var files = await models.EnsureAsync(
                model,
                new SetterProgress(report =>
                {
                    lock (_lock)
                    {
                        if (!_disposed)
                        {
                            Download = report;
                        }
                    }
                }),
                cancellationToken).ConfigureAwait(false);

            lock (_lock)
            {
                if (_disposed)
                {
                    return;
                }
            }

            var recognizer = create(files);
            lock (_lock)
            {
                if (_disposed)
                {
                    recognizer.Dispose();
                    return;
                }

                _recognizer = recognizer;
                Download = null;
            }
        }
        catch (OperationCanceledException)
        {
            lock (_lock)
            {
                Download = null;
            }

            throw;
        }
        catch (Exception exception)
        {
            logger.LogWarning(exception, "Could not load the speech model {Model}", model);
            lock (_lock)
            {
                Download = null;
                Problem = "speech model failed";
            }
        }
    }

    // Runs on the UI thread when an input's capture stops.
    public void OnCaptureStopped(Input input)
    {
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            var state = _states[input];
            if (state.Open is { } open)
            {
                var endedAt = open.HasEnded ? open.EndedAt : state.LastFrameEnd;
                Close(input, open, endedAt, raiseSignal: true);
            }

            state.Buffer.Clear();
            state.QuietSince = null;
            state.LastLoudEnd = 0;
            _recognizer?.Reset(input);
        }
    }

    public void Dispose()
    {
        ISpeechRecognizer? recognizer;
        Task decoding;
        lock (_lock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            recognizer = _recognizer;
            _recognizer = null;
            decoding = _decoding;
        }

        if (recognizer is null)
        {
            return;
        }

        if (decoding.IsCompleted)
        {
            recognizer.Dispose();
            return;
        }

        _ = decoding.ContinueWith(
            _ => recognizer.Dispose(), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    internal static string JoinOverlappingParts(IReadOnlyList<string> parts)
    {
        var result = new StringBuilder();
        foreach (var part in parts)
        {
            var nextWords = part.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var previousWords = result.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var max = Math.Min(3, Math.Min(previousWords.Length, nextWords.Length));
            var skip = 0;
            for (var count = max; count >= 1; count--)
            {
                var matches = true;
                for (var index = 0; index < count; index++)
                {
                    if (!string.Equals(
                            previousWords[previousWords.Length - count + index], nextWords[index], StringComparison.OrdinalIgnoreCase))
                    {
                        matches = false;
                        break;
                    }
                }

                if (matches)
                {
                    skip = count;
                    break;
                }
            }

            if (skip >= nextWords.Length)
            {
                continue;
            }

            if (result.Length > 0)
            {
                result.Append(' ');
            }

            result.Append(string.Join(' ', nextWords.Skip(skip)));
        }

        return result.ToString().Trim();
    }

    internal static bool IsNoiseTranscript(string text) =>
        text.All(character => char.IsWhiteSpace(character) || char.IsPunctuation(character) || char.IsSymbol(character))
        || NoiseTranscriptPattern().IsMatch(text);

    [GeneratedRegex(@"^\s*((\[[^\]]+\]|\([^)]+\))\s*)+$")]
    private static partial Regex NoiseTranscriptPattern();

    private void HandleStarted(Input input, InputState state, long timestamp)
    {
        if (state.Open is { } existing)
        {
            // A new speech run within the one-second pause belongs to the Utterance already open.
            if (existing.HasEnded)
            {
                existing.HasEnded = false;
                existing.EndedAt = 0;
                state.QuietSince = null;
            }

            return;
        }

        OpenUtterance(state, timestamp);
        mainThread.Post(() => SpeechStarted?.Invoke(input, timestamp));
        CutOther(input, timestamp);
    }

    private static void HandleEnded(InputState state, long timestamp)
    {
        if (state.Open is not { HasEnded: false } open)
        {
            return;
        }

        open.HasEnded = true;
        open.EndedAt = timestamp;
    }

    // Takes 0.5 s of audio before the speech start and drops the rest of the rolling buffer's older frames.
    private void OpenUtterance(InputState state, long startedAt)
    {
        var floor = startedAt - _preRollTicks;
        var first = 0;
        while (first < state.Buffer.Count && state.Buffer[first].Timestamp < floor)
        {
            first++;
        }

        if (first > 0)
        {
            state.Buffer.RemoveRange(0, first);
        }

        state.Open = new UtteranceState(startedAt);
        state.QuietSince = null;
        state.LastLoudEnd = startedAt;
    }

    // Keeps enough recent frames for the 0.5 s pre-roll, with room for the VAD back-dating the start.
    private void KeepRecent(InputState state, long latestTimestamp)
    {
        var cutoff = latestTimestamp - _rollingTicks;
        var first = 0;
        while (first < state.Buffer.Count && state.Buffer[first].Timestamp < cutoff)
        {
            first++;
        }

        if (first > 0)
        {
            state.Buffer.RemoveRange(0, first);
        }
    }

    private void CutOther(Input cuttingInput, long timestamp)
    {
        var otherInput = cuttingInput == Input.Me ? Input.Others : Input.Me;
        var other = _states[otherInput];
        if (other.Open is not { } open || timestamp <= open.StartedAt)
        {
            return;
        }

        if (open.HasEnded)
        {
            Close(otherInput, open, open.EndedAt, raiseSignal: true);
            return;
        }

        // The other input is still speaking. Its first part ends here, and a continuation starting one tick later keeps the order
        // of the Utterance that cut it.
        var continuation = new List<AudioFrame>();
        var firstPart = new List<AudioFrame>();
        foreach (var frame in other.Buffer)
        {
            if (frame.Timestamp < timestamp)
            {
                firstPart.Add(frame);
            }
            else
            {
                continuation.Add(frame);
            }
        }

        other.Buffer.Clear();
        other.Buffer.AddRange(continuation);
        other.Open = new UtteranceState(timestamp + 1);
        QueueUtterance(otherInput, open.StartedAt, timestamp, firstPart);
    }

    private void Close(Input input, UtteranceState open, long endedAt, bool raiseSignal)
    {
        var state = _states[input];
        var limit = endedAt + _postRollTicks;
        var frames = state.Buffer.Where(frame => frame.Timestamp < limit).ToList();
        state.Buffer.Clear();
        state.Open = null;
        state.QuietSince = null;
        state.LastLoudEnd = 0;
        QueueUtterance(input, open.StartedAt, endedAt, frames);
        if (raiseSignal)
        {
            mainThread.Post(() => SpeechEnded?.Invoke(input, endedAt));
        }
    }

    private void QueueUtterance(Input input, long startedAt, long endedAt, List<AudioFrame> frames)
    {
        if (_disposed || _recognizer is null)
        {
            return;
        }

        if (endedAt - startedAt < _minSpeechTicks)
        {
            return;
        }

        var samples = ToSamples(frames);
        if (!IsLoudEnough(samples))
        {
            return;
        }

        var recognizer = _recognizer;
        var utterance = new Utterance(input, startedAt, endedAt, "");
        var previous = _decoding;
        _decoding = Task.Run(async () =>
        {
            try
            {
                await previous.ConfigureAwait(false);
                var text = Decode(recognizer, samples).Trim();
                if (text.Length == 0 || IsNoiseTranscript(text) || _disposed)
                {
                    return;
                }

                var transcribed = utterance with { Text = text };
                mainThread.Post(() => Transcribed?.Invoke(transcribed));
            }
            catch (Exception exception)
            {
                logger.LogWarning(exception, "Could not transcribe an Utterance");
            }
        });
    }

    private static string Decode(ISpeechRecognizer recognizer, float[] samples)
    {
        if (samples.Length <= WindowSamples)
        {
            return recognizer.Transcribe(samples);
        }

        var parts = new List<string>();
        for (var start = 0; start < samples.Length; start += StepSamples)
        {
            var count = Math.Min(WindowSamples, samples.Length - start);
            var part = recognizer.Transcribe(samples.AsSpan(start, count).ToArray()).Trim();
            if (part.Length > 0)
            {
                parts.Add(part);
            }
        }

        return JoinOverlappingParts(parts);
    }

    private static float[] ToSamples(List<AudioFrame> frames)
    {
        var samples = new float[frames.Sum(frame => frame.Samples.Length)];
        var offset = 0;
        foreach (var frame in frames)
        {
            frame.Samples.CopyTo(samples, offset);
            offset += frame.Samples.Length;
        }

        return samples;
    }

    // Evaluates the RMS level of the loudest 25 ms frame, stepped by 10 ms, as the old SpeechEvidenceGate did.
    private static bool IsLoudEnough(float[] samples)
    {
        if (samples.Length < FrameSamples)
        {
            return false;
        }

        var loudest = double.NegativeInfinity;
        for (var start = 0; start + FrameSamples <= samples.Length; start += HopSamples)
        {
            double sum = 0;
            for (var index = 0; index < FrameSamples; index++)
            {
                var sample = samples[start + index];
                sum += sample * (double)sample;
            }

            var level = 10 * Math.Log10(sum / FrameSamples + LevelFloor);
            if (level > loudest)
            {
                loudest = level;
            }
        }

        return loudest >= MinFrameLevelDb;
    }

    private sealed class InputState
    {
        public List<AudioFrame> Buffer { get; } = [];

        public UtteranceState? Open { get; set; }

        public long LastFrameEnd { get; set; }

        public long? QuietSince { get; set; }

        public long LastLoudEnd { get; set; }
    }

    private sealed class UtteranceState(long startedAt)
    {
        public long StartedAt { get; } = startedAt;

        public bool HasEnded { get; set; }

        public long EndedAt { get; set; }
    }

    // Reports progress on the calling thread, unlike Progress<T>, which posts to a synchronization context or the thread pool.
    private sealed class SetterProgress(Action<ModelDownload> report) : IProgress<ModelDownload>
    {
        public void Report(ModelDownload value) => report(value);
    }
}
