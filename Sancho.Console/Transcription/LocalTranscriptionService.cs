using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;
using System.Threading.Channels;
using System.Collections.Concurrent;
using Microsoft.Extensions.Logging;
using SherpaOnnx;

namespace Sancho.Console.Transcription;

/// <summary>
/// Local speech-to-text via sherpa-onnx: silero VAD for utterance
/// segmentation + offline (non-streaming) whisper .en int8 for decode
/// (size selected via <c>--model</c> / the <c>model</c> config key;
/// default small.en).
/// Whisper sees the whole utterance — long utterances are decoded in 28 s
/// windows internally and joined, so a single transcript still arrives per
/// utterance. Segmented utterances arrive as
/// <see cref="TranscriptionEvent.Completed"/> events at utterance end —
/// there are no live deltas. No audio ever leaves the machine.
/// </summary>
/// <remarks>
/// Events flow from the producer through an unbounded channel: the iterator
/// must yield live deltas, and C# forbids <c>yield return</c> inside a try
/// block with a catch clause, so all error handling lives in
/// <see cref="ProduceAsync"/> instead.
/// </remarks>
public sealed class LocalTranscriptionService(
    ILogger<LocalTranscriptionService> logger,
    LocalSttModels models)
{
    private const int CaptureSampleRate = 24000;
    private const int VadSampleRate = 16000;

    // The recognizer is not thread-safe and decode is CPU-bound, so meeting
    // mode's two streams serialize their decodes on this lock.
    private readonly object _decodeLock = new();
    private IReadOnlyDictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics> _lastStreamMetrics
        = new Dictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics>();

    /// <summary>Decode and input counters for the most recently started multi-stream run.</summary>
    internal IReadOnlyDictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics> StreamMetrics
        => _lastStreamMetrics;

    /// <summary>How much pre-speech audio the pending buffer keeps while nothing has been said.</summary>
    private const int SilencePreRollSamples = CaptureSampleRate * 2;

    /// <summary>
    /// Whisper is trained on 30 s of audio — beyond that its positional
    /// embeddings extrapolate and output degrades. Long utterances are
    /// decoded in windows this long and the texts joined.
    /// </summary>
    private const int WhisperWindowSamples = 28 * VadSampleRate;

    /// <summary>
    /// Overlap between adjacent windows, so a word straddling the boundary
    /// is complete in at least one window. Duplicates whisper produces for
    /// the shared region are stripped when the texts are joined.
    /// </summary>
    private const int WhisperOverlapSamples = VadSampleRate; // 1 s — longer than almost any word

    public async IAsyncEnumerable<TranscriptionEvent> TranscribeAsync(
        IAsyncEnumerable<byte[]> audioInput,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var evt in WithoutAgentIds(
                           TranscribeStreamsAsync([("single", true, audioInput)], ct: ct), ct))
            yield return evt;
    }

    /// <summary>Transcribes the microphone and system output through the shared recognizer.</summary>
    public async IAsyncEnumerable<TranscriptionEvent> TranscribeMeetingAsync(
        IAsyncEnumerable<byte[]> micInput,
        IAsyncEnumerable<byte[]> loopbackInput,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var evt in WithoutAgentIds(
                           TranscribeStreamsAsync(
                               [("mic", true, micInput), ("others", false, loopbackInput)], ct: ct), ct))
            yield return evt;
    }

    private static async IAsyncEnumerable<TranscriptionEvent> WithoutAgentIds(
        IAsyncEnumerable<TranscriptionEvent> events,
        [EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var evt in events.WithCancellation(ct))
        {
            yield return evt switch
            {
                TranscriptionEvent.Completed completed => completed with { AgentId = null },
                TranscriptionEvent.SpeechDetected detected => detected with { AgentId = null },
                TranscriptionEvent.Decoding decoding => decoding with { AgentId = null },
                TranscriptionEvent.CandidateDropped dropped => dropped with { AgentId = null },
                TranscriptionEvent.Connected connected => connected,
                TranscriptionEvent.Reconnecting reconnecting => reconnecting,
                TranscriptionEvent.Failed failed => failed,
                TranscriptionEvent.Delta delta => delta,
                _ => throw new UnreachableException($"Unknown transcription event: {evt.GetType().Name}"),
            };
        }
    }
    /// <summary>Transcribes independent per-agent streams through one shared recognizer.</summary>
    internal async IAsyncEnumerable<TranscriptionEvent> TranscribeStreamsAsync(
        IReadOnlyList<(string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)> streams,
        IReadOnlyDictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics>? metrics = null,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        metrics ??= streams.ToDictionary(
            stream => (stream.AgentId, stream.FromMic), _ => new TranscriptionStreamMetrics());
        _lastStreamMetrics = metrics;
        var events = Channel.CreateUnbounded<TranscriptionEvent>(
            new UnboundedChannelOptions { SingleWriter = false, SingleReader = true });
        var producer = ProduceStreamsAsync(EnumerateStreams(streams), events.Writer, metrics, ct);
        try
        {
            await foreach (var evt in events.Reader.ReadAllAsync())
                yield return evt;
        }
        finally
        {
            await producer;
        }
    }

    /// <summary>Transcribes streams registered during the run through one shared recognizer.</summary>
    internal async IAsyncEnumerable<TranscriptionEvent> TranscribeStreamsAsync(
        ChannelReader<(string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)> streams,
        ConcurrentDictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics> metrics,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        _lastStreamMetrics = metrics;
        var events = Channel.CreateUnbounded<TranscriptionEvent>(
            new UnboundedChannelOptions { SingleWriter = false, SingleReader = true });
        var producer = ProduceStreamsAsync(streams.ReadAllAsync(ct), events.Writer, metrics, ct);
        try
        {
            await foreach (var evt in events.Reader.ReadAllAsync())
                yield return evt;
        }
        finally
        {
            await producer;
        }
    }

    private static async IAsyncEnumerable<(string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)>
        EnumerateStreams(IReadOnlyList<(string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)> streams)
    {
        foreach (var stream in streams)
            yield return stream;
        await Task.CompletedTask;
    }

    private async Task ProduceStreamsAsync(
        IAsyncEnumerable<(string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)> streams,
        ChannelWriter<TranscriptionEvent> events,
        IReadOnlyDictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics>? metrics,
        CancellationToken ct)
    {
        try
        {
            var modelDir = await models.EnsureDownloadedAsync(ct);
            if (modelDir is null)
            {
                events.TryWrite(new TranscriptionEvent.Failed(
                    "Could not download the speech model — check your connection and restart Sancho."));
                return;
            }

            using var recognizer = CreateRecognizer(modelDir);
            events.TryWrite(new TranscriptionEvent.Connected());
            await RunRegisteredStreamsAsync(streams, stream =>
            {
                TranscriptionStreamMetrics? counters = null;
                if (metrics is not null)
                    metrics.TryGetValue((stream.AgentId, stream.FromMic), out counters);
                return RunStreamAsync(
                    stream.Audio, modelDir, recognizer, events, ct,
                    stream.FromMic, stream.AgentId, counters);
            }, ct);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException
                                       or DllNotFoundException or BadImageFormatException)
        {
            logger.LogError("Local transcription stopped: {Message}", ex.Message);
            events.TryWrite(new TranscriptionEvent.Failed($"Local transcription stopped: {ex.Message}"));
        }
        finally
        {
            events.TryComplete();
        }
    }

    internal static async Task RunRegisteredStreamsAsync(
        IAsyncEnumerable<(string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio)> streams,
        Func<(string AgentId, bool FromMic, IAsyncEnumerable<byte[]> Audio), Task> startStream,
        CancellationToken ct)
    {
        var streamTasks = new List<Task>();
        await foreach (var stream in streams.WithCancellation(ct))
            streamTasks.Add(startStream(stream));
        await Task.WhenAll(streamTasks);
    }

    private async Task RunStreamAsync(
        IAsyncEnumerable<byte[]> audioInput,
        string modelDir,
        OfflineRecognizer recognizer,
        ChannelWriter<TranscriptionEvent> events,
        CancellationToken ct,
        bool isMic,
        string? agentId = null,
        TranscriptionStreamMetrics? metrics = null)
    {
        try
        {
            using var vad = CreateVad(modelDir);

            // Pending accumulates the 24 kHz audio since the last utterance, so
            // every decode gets its full pre-roll for free (silero's onset
            // detection lags speech by a window or two). Decoding pending — not
            // the VAD's own 16 kHz segment — keeps the pre-roll; Decode()
            // resamples it to the model's 16 kHz rate.
            var pending = new List<float>();
            var vadBatch = new List<float>();
            var hadSpeech = false;

            await ConsumeStreamAsync(audioInput, ct, chunk =>
            {
                metrics?.ChunkReceived();
                var samples = ToSamples(chunk);
                pending.AddRange(samples);
                if (!hadSpeech && pending.Count > SilencePreRollSamples)
                    pending.RemoveRange(0, pending.Count - SilencePreRollSamples);

                vadBatch.AddRange(ResampleTo16k(samples));

                // Feed the VAD once per 500 ms instead of every chunk: each
                // silero Run() leaves ORT threads spinning for a while, so ten
                // calls per second cost ~0.5 idle cores and two cost ~0.1.
                if (vadBatch.Count >= VadSampleRate / 2)
                {
                    vad.AcceptWaveform(vadBatch.ToArray());
                    vadBatch.Clear();
                    if (vad.IsSpeechDetected() && !hadSpeech)
                    {
                        hadSpeech = true;
                        events.TryWrite(new TranscriptionEvent.SpeechDetected(isMic, agentId));
                    }

                    DecodeReadySegments(vad, recognizer, pending, events, ref hadSpeech, isMic, agentId, metrics);
                }
            }, () =>
            {
                vad.Flush();
                DecodeReadySegments(vad, recognizer, pending, events, ref hadSpeech, isMic, agentId, metrics);
            });

            // The channel completed without cancellation — force out the final
            // utterance so its text still reaches Claude on graceful shutdown.
        }
        catch (OperationCanceledException)
        {
            // Ctrl+C — stop without waiting for the engine to settle.
        }
    }

    /// <summary>Calls the finalizer only after graceful stream completion.</summary>
    internal static async Task ConsumeStreamAsync(
        IAsyncEnumerable<byte[]> audio,
        CancellationToken ct,
        Action<byte[]> acceptChunk,
        Action complete)
    {
        await foreach (var chunk in audio.WithCancellation(ct))
            acceptChunk(chunk);
        complete();
    }

    /// <summary>
    /// Decodes every segment the VAD has finished. The segment itself only
    /// marks the boundary — the audio sent to the recognizer is the pending
    /// buffer, which starts before the segment's speech and ends on the
    /// trailing silence that closed it.
    /// </summary>
    private void DecodeReadySegments(
        VoiceActivityDetector vad,
        OfflineRecognizer recognizer,
        List<float> pending,
        ChannelWriter<TranscriptionEvent> events,
        ref bool hadSpeech,
        bool isMic,
        string? agentId = null,
        TranscriptionStreamMetrics? metrics = null)
    {
        while (!vad.IsEmpty())
        {
            var segment = vad.Front();
            vad.Pop();
            if (segment.Samples.Length < VadSampleRate / 2 || !hadSpeech)
            {
                if (hadSpeech)
                {
                    events.TryWrite(new TranscriptionEvent.Decoding(isMic, agentId));
                    events.TryWrite(new TranscriptionEvent.CandidateDropped(isMic, agentId));
                    hadSpeech = false;
                }
                continue;
            }

            events.TryWrite(new TranscriptionEvent.Decoding(isMic, agentId));

            string transcript;
            float[] decodedAudio;
            metrics?.DecodeStarted();
            metrics?.DecodeActive();
            var waitStart = Stopwatch.GetTimestamp();
            try
            {
                lock (_decodeLock)
                {
                    metrics?.LockAcquired(Stopwatch.GetElapsedTime(waitStart));
                    var decodeStart = Stopwatch.GetTimestamp();
                    (transcript, decodedAudio) = Decode(recognizer, pending);
                    metrics?.DecodeCompleted(Stopwatch.GetElapsedTime(decodeStart));
                }
            }
            finally { metrics?.DecodeInactive(); }

            pending.Clear();
            hadSpeech = false;

            // The gate is pure and runs outside the decode lock so meeting
            // mode's other stream can decode while this candidate is judged.
            // Dispatch lives on the candidate: a new outcome cannot compile
            // without implementing ToTerminalEvent.
            events.TryWrite(
                DecideCandidate(transcript, decodedAudio).ToTerminalEvent(logger, isMic, agentId));
        }
    }

    /// <summary>The gate's verdict for one decoded candidate (trimmed text + typed reason).</summary>
    internal abstract record TranscriptCandidate
    {
        private TranscriptCandidate() { }

        /// <summary>Converts this outcome into the terminal transcription event.</summary>
        internal abstract TranscriptionEvent ToTerminalEvent(ILogger logger, bool isMic, string? agentId = null);

        /// <summary>A transcript to emit; <see cref="Text"/> is trimmed.</summary>
        internal sealed record Accepted(string Text) : TranscriptCandidate
        {
            internal override TranscriptionEvent ToTerminalEvent(ILogger logger, bool isMic, string? agentId = null)
                => new TranscriptionEvent.Completed(Text, isMic, agentId);
        }

        /// <summary>A transcript to drop; <see cref="Text"/> is trimmed.</summary>
        internal sealed record Rejected(string Text, CandidateRejection Reason) : TranscriptCandidate
        {
            internal override TranscriptionEvent ToTerminalEvent(ILogger logger, bool isMic, string? agentId = null)
            {
                logger.LogDebug(
                    "Dropped transcript candidate ({Reason}): {Text}", Reason, Text);
                return new TranscriptionEvent.CandidateDropped(isMic, agentId);
            }
        }

    }

    /// <summary>
    /// Pure accept/drop decision: audio evidence from the gate plus the existing
    /// text filter. Non-speech audio is rejected before the text is considered,
    /// and empty or noise-only text is rejected even when the audio looks fine.
    /// </summary>
    internal static TranscriptCandidate DecideCandidate(string text, ReadOnlySpan<float> decoded16k)
    {
        var trimmed = text.Trim();
        if (SpeechEvidenceGate.Evaluate(decoded16k) is SpeechEvidence.Rejected audio)
            return new TranscriptCandidate.Rejected(trimmed, audio.Reason);
        if (string.IsNullOrWhiteSpace(trimmed))
            return new TranscriptCandidate.Rejected(trimmed, CandidateRejection.EmptyText);
        if (IsNoiseTranscript(trimmed))
            return new TranscriptCandidate.Rejected(trimmed, CandidateRejection.NoiseTranscript);
        return new TranscriptCandidate.Accepted(trimmed);
    }

    /// <summary>
    /// Batch-decodes one utterance and returns its final transcript. Utterances
    /// longer than the whisper window are decoded in 28 s windows with a 1 s
    /// overlap (so no word is cut at a window boundary) and the texts joined
    /// with the duplicated overlap words stripped — the caller still gets a
    /// single transcript per utterance, so minutes of continuous speech arrive
    /// as one text, never split.
    /// </summary>
    private static (string Transcript, float[] DecodedAudio) Decode(
        OfflineRecognizer recognizer, List<float> samples)
    {
        // Feed the model its native 16 kHz rate. whisper's 80-dim log-mel
        // features only span 0-8 kHz, so the linear 3:2 resampler's aliasing
        // (which lands above 8 kHz) is invisible to the model — and matching
        // the rate means sherpa never creates its own resampler, which would
        // print a LOGE "Creating a resampler" message to stderr per decode.
        var samples16k = ResampleTo16k(samples.ToArray());
        if (samples16k.Length <= WhisperWindowSamples)
            return (DecodeWindow(recognizer, samples16k), samples16k);

        var parts = new List<string>();
        for (var start = 0; start < samples16k.Length; start += WhisperWindowSamples - WhisperOverlapSamples)
        {
            var count = Math.Min(WhisperWindowSamples, samples16k.Length - start);
            var text = DecodeWindow(recognizer, samples16k.AsSpan(start, count).ToArray()).Trim();
            if (text.Length > 0)
                parts.Add(text);
        }

        return (JoinOverlappingParts(parts), samples16k);
    }

    /// <summary>
    /// Joins the transcripts of overlapping windows. The shared overlap region
    /// is transcribed by both windows, so each part after the first starts
    /// with words the previous part already ended with — strip those.
    /// </summary>
    internal static string JoinOverlappingParts(List<string> parts)
    {
        var result = new StringBuilder(parts[0]);
        for (var i = 1; i < parts.Count; i++)
        {
            var prevWords = result.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var nextWords = parts[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);

            // Find the longest run (up to 3 words — the 1 s overlap holds
            // at most a couple) that repeats at the seam, and skip it.
            var max = Math.Min(3, Math.Min(prevWords.Length, nextWords.Length));
            var skip = 0;
            for (var k = max; k >= 1; k--)
            {
                var match = true;
                for (var j = 0; j < k; j++)
                {
                    if (!string.Equals(prevWords[prevWords.Length - k + j], nextWords[j],
                            StringComparison.OrdinalIgnoreCase))
                    {
                        match = false;
                        break;
                    }
                }

                if (match)
                {
                    skip = k;
                    break;
                }
            }

            if (skip < nextWords.Length)
            {
                result.Append(' ');
                result.Append(string.Join(' ', nextWords.Skip(skip)));
            }
        }

        return result.ToString().Trim();
    }

    /// <summary>
    /// True when whisper hallucinated on non-speech audio instead of returning
    /// empty text: caption tags from its training data ("[BLANK_AUDIO]",
    /// "[SILENCE]", "[MUSIC]") or punctuation-only output (".", "…", "♪").
    /// These are noise, not user speech, and must not reach the agent.
    /// </summary>
    internal static bool IsNoiseTranscript(string text)
    {
        if (text.All(c => char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsSymbol(c)))
            return true;
        return Regex.IsMatch(text, @"^\s*((\[[^\]]+\]|\([^)]+\))\s*)+$");
    }

    /// <summary>Decodes one whisper-sized window of 16 kHz samples.</summary>
    internal static string DecodeWindow(OfflineRecognizer recognizer, float[] window)
    {
        using var stream = recognizer.CreateStream();
        stream.AcceptWaveform(VadSampleRate, window);
        recognizer.Decode(stream);
        return stream.Result.Text;
    }

    /// <summary>Builds the VAD for utterance segmentation.</summary>
    private static VoiceActivityDetector CreateVad(string modelDir)
    {
        var config = new VadModelConfig();
        config.SileroVad.Model = Path.Combine(modelDir, LocalSttModels.SileroVadFileName);
        // Slightly above silero's 0.5 default: opening a segment needs more
        // speech confidence, so keyboard clacks and room noise stop triggering
        // decodes that whisper answers with "[BLANK_AUDIO]" / "[SILENCE]"
        // hallucinations. Quiet speech still registers.
        config.SileroVad.Threshold = 0.6f;
        // 1.5 s of silence closes a segment: with 0.5 s every mid-sentence
        // pause split the utterance, and whisper hallucinated on the short
        // leftover chunks ("half-baked sentences" to Claude). The longer
        // silence costs ~1 s of extra latency after the speaker stops.
        config.SileroVad.MinSilenceDuration = 1.5f;
        config.SileroVad.MinSpeechDuration = 0.25f;
        // Long continuous speech must not be split: silero's default force-ends
        // a segment after 20 s, cutting a monologue into pieces. The 10-minute
        // cap is far beyond any realistic utterance and only exists to keep the
        // VAD buffer bounded — Decode() handles the whisper 30 s window itself.
        config.SileroVad.MaxSpeechDuration = 600f;
        config.SileroVad.WindowSize = 512;
        config.SampleRate = VadSampleRate; // silero's native rate; capture audio is resampled to it
        config.NumThreads = 1;             // silero is tiny — extra threads only spin
        return new VoiceActivityDetector(config, 660); // buffer must exceed MaxSpeechDuration
    }

    /// <summary>Builds the recognizer for the selected offline whisper .en int8 model.</summary>
    private OfflineRecognizer CreateRecognizer(string modelDir)
    {
        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = 16000; // the model's rate; capture audio is resampled to it
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Whisper.Encoder =
            Path.Combine(modelDir, models.Spec.EncoderFile);
        config.ModelConfig.Whisper.Decoder =
            Path.Combine(modelDir, models.Spec.DecoderFile);
        config.ModelConfig.Whisper.Language = ""; // auto-detect; the .en model is English-only
        config.ModelConfig.Whisper.Task = "transcribe";
        config.ModelConfig.Tokens = Path.Combine(modelDir, models.Spec.TokensFile);
        config.ModelConfig.Provider = "cpu";
        // whisper decode is heavier than zipformer was. 4 is uniform across
        // sizes — the count sizes ONNX Runtime's thread pool, not the model.
        config.ModelConfig.NumThreads = 4;
        config.DecodingMethod = "greedy_search";
        return new OfflineRecognizer(config);
    }

    /// <summary>Converts one PCM16 mono chunk into normalized float samples.</summary>
    internal static float[] ToSamples(byte[] chunk)
    {
        var samples = new float[chunk.Length / 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(chunk.AsSpan(i * 2, 2)) / 32768f;
        return samples;
    }

    /// <summary>
    /// Resamples 24 kHz capture audio to the 16 kHz model rate by linear
    /// interpolation (3:2). Both consumers get this output: the VAD only
    /// needs the speech envelope, and whisper's log-mel features only span
    /// 0-8 kHz, so the aliasing from the cheap resampler (above 8 kHz) never
    /// reaches either model.
    /// </summary>
    internal static float[] ResampleTo16k(float[] samples)
    {
        var count = samples.Length * 2 / 3;
        var resampled = new float[count];
        for (var i = 0; i < count; i++)
        {
            var position = i * 1.5f;
            var first = (int)position;
            var fraction = position - first;
            var second = Math.Min(first + 1, samples.Length - 1);
            resampled[i] = samples[first] * (1 - fraction) + samples[second] * fraction;
        }
        return resampled;
    }
}
