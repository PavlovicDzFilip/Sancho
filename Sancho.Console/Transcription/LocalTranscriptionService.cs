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

public sealed partial class LocalTranscriptionService(
    ILogger<LocalTranscriptionService> logger,
    LocalSttModels models)
{
    private const int CaptureSampleRate = 24000;
    private const int VadSampleRate = 16000;


    private readonly Lock _decodeLock = new();

    private IReadOnlyDictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics> _lastStreamMetrics
        = new Dictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics>();


    internal IReadOnlyDictionary<(string AgentId, bool FromMic), TranscriptionStreamMetrics> StreamMetrics
        => _lastStreamMetrics;


    private const int SilencePreRollSamples = CaptureSampleRate * 2;


    private const int WhisperWindowSamples = 28 * VadSampleRate;


    private const int WhisperOverlapSamples = VadSampleRate;

    public async IAsyncEnumerable<TranscriptionEvent> TranscribeAsync(
        IAsyncEnumerable<byte[]> audioInput,
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        await foreach (var evt in WithoutAgentIds(
                           TranscribeStreamsAsync([("single", true, audioInput)], ct: ct), ct))
            yield return evt;
    }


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
                _ => throw new UnreachableException($"Unknown transcription event: {evt.GetType().Name}")
            };
        }
    }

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
            await foreach (var evt in events.Reader.ReadAllAsync(ct))
                yield return evt;
        }
        finally
        {
            await producer;
        }
    }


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
            await foreach (var evt in events.Reader.ReadAllAsync(ct))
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
                metrics?.TryGetValue((stream.AgentId, stream.FromMic), out counters);
                return RunStreamAsync(
                    stream.Audio, modelDir, recognizer, events,
                    stream.FromMic, stream.AgentId, counters, ct);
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
        bool isMic,
        string? agentId = null,
        TranscriptionStreamMetrics? metrics = null,
        CancellationToken ct = default)
    {
        try
        {
            using var vad = CreateVad(modelDir);


            var pending = new List<float>();
            var vadBatch = new List<float>();
            var hadSpeech = false;

            await ConsumeStreamAsync(audioInput, chunk =>
            {
                metrics?.ChunkReceived();
                var samples = ToSamples(chunk);
                pending.AddRange(samples);
                if (!hadSpeech && pending.Count > SilencePreRollSamples)
                    pending.RemoveRange(0, pending.Count - SilencePreRollSamples);

                vadBatch.AddRange(ResampleTo16K(samples));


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
            }, ct);
        }
        catch (OperationCanceledException)
        {
        }
    }


    internal static async Task ConsumeStreamAsync(
        IAsyncEnumerable<byte[]> audio,
        Action<byte[]> acceptChunk,
        Action complete,
        CancellationToken ct)
    {
        await foreach (var chunk in audio.WithCancellation(ct))
            acceptChunk(chunk);
        complete();
    }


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
            finally
            {
                metrics?.DecodeInactive();
            }

            pending.Clear();
            hadSpeech = false;


            events.TryWrite(
                DecideCandidate(transcript, decodedAudio).ToTerminalEvent(logger, isMic, agentId));
        }
    }


    internal abstract record TranscriptCandidate
    {
        private TranscriptCandidate()
        {
        }


        internal abstract TranscriptionEvent ToTerminalEvent(ILogger logger, bool isMic, string? agentId = null);


        internal sealed record Accepted(string Text) : TranscriptCandidate
        {
            internal override TranscriptionEvent ToTerminalEvent(ILogger logger, bool isMic, string? agentId = null)
                => new TranscriptionEvent.Completed(Text, isMic, agentId);
        }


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


    internal static TranscriptCandidate DecideCandidate(string text, ReadOnlySpan<float> decoded16K)
    {
        var trimmed = text.Trim();
        if (SpeechEvidenceGate.Evaluate(decoded16K) is SpeechEvidence.Rejected audio)
            return new TranscriptCandidate.Rejected(trimmed, audio.Reason);
        if (string.IsNullOrWhiteSpace(trimmed))
            return new TranscriptCandidate.Rejected(trimmed, CandidateRejection.EmptyText);
        if (IsNoiseTranscript(trimmed))
            return new TranscriptCandidate.Rejected(trimmed, CandidateRejection.NoiseTranscript);
        return new TranscriptCandidate.Accepted(trimmed);
    }


    private static (string Transcript, float[] DecodedAudio) Decode(
        OfflineRecognizer recognizer, List<float> samples)
    {
        var samples16K = ResampleTo16K(samples.ToArray());
        if (samples16K.Length <= WhisperWindowSamples)
            return (DecodeWindow(recognizer, samples16K), samples16K);

        var parts = new List<string>();
        for (var start = 0; start < samples16K.Length; start += WhisperWindowSamples - WhisperOverlapSamples)
        {
            var count = Math.Min(WhisperWindowSamples, samples16K.Length - start);
            var text = DecodeWindow(recognizer, samples16K.AsSpan(start, count).ToArray()).Trim();
            if (text.Length > 0)
                parts.Add(text);
        }

        return (JoinOverlappingParts(parts), samples16K);
    }


    internal static string JoinOverlappingParts(List<string> parts)
    {
        var result = new StringBuilder(parts[0]);
        for (var i = 1; i < parts.Count; i++)
        {
            var prevWords = result.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries);
            var nextWords = parts[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);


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


    internal static bool IsNoiseTranscript(string text)
    {
        return text.All(c => char.IsWhiteSpace(c) || char.IsPunctuation(c) || char.IsSymbol(c))
               || NoiseTranscriptPattern().IsMatch(text);
    }

    [GeneratedRegex(@"^\s*((\[[^\]]+\]|\([^)]+\))\s*)+$")]
    private static partial Regex NoiseTranscriptPattern();


    internal static string DecodeWindow(OfflineRecognizer recognizer, float[] window)
    {
        using var stream = recognizer.CreateStream();
        stream.AcceptWaveform(VadSampleRate, window);
        recognizer.Decode(stream);
        return stream.Result.Text;
    }


    private static VoiceActivityDetector CreateVad(string modelDir)
    {
        var config = new VadModelConfig();
        config.SileroVad.Model = Path.Combine(modelDir, LocalSttModels.SileroVadFileName);


        config.SileroVad.Threshold = 0.6f;


        config.SileroVad.MinSilenceDuration = 1.5f;
        config.SileroVad.MinSpeechDuration = 0.25f;


        config.SileroVad.MaxSpeechDuration = 600f;
        config.SileroVad.WindowSize = 512;
        config.SampleRate = VadSampleRate;
        config.NumThreads = 1;
        return new VoiceActivityDetector(config, 660);
    }


    private OfflineRecognizer CreateRecognizer(string modelDir)
    {
        var config = new OfflineRecognizerConfig();
        config.FeatConfig.SampleRate = 16000;
        config.FeatConfig.FeatureDim = 80;
        config.ModelConfig.Whisper.Encoder =
            Path.Combine(modelDir, models.Spec.EncoderFile);
        config.ModelConfig.Whisper.Decoder =
            Path.Combine(modelDir, models.Spec.DecoderFile);
        config.ModelConfig.Whisper.Language = "";
        config.ModelConfig.Whisper.Task = "transcribe";
        config.ModelConfig.Tokens = Path.Combine(modelDir, models.Spec.TokensFile);
        config.ModelConfig.Provider = "cpu";


        config.ModelConfig.NumThreads = 4;
        config.DecodingMethod = "greedy_search";
        return new OfflineRecognizer(config);
    }


    internal static float[] ToSamples(byte[] chunk)
    {
        var samples = new float[chunk.Length / 2];
        for (var i = 0; i < samples.Length; i++)
            samples[i] = BinaryPrimitives.ReadInt16LittleEndian(chunk.AsSpan(i * 2, 2)) / 32768f;
        return samples;
    }


    internal static float[] ResampleTo16K(float[] samples)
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