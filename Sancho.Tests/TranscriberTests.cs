using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Sancho.Audio;
using Sancho.Speech;
using Sancho.Storage;

namespace Sancho.Tests;

public class TranscriberTests
{
    private const float Loud = 0.3f;

    private const float Quiet = 0.005f;

    private const long FrameTicks = AudioFrame.Length * 10_000_000L / AudioFrame.SampleRate;

    [Fact]
    public async Task Pause_OfOneSecond_SplitsIntoTwoUtterances()
    {
        using var rig = new Rig("first", "second", "first");
        var startedAt = rig.Next;
        rig.Emit(Input.Me, Loud, 10);
        var firstEnd = rig.Emit(Input.Me, 0, 1);
        rig.Emit(Input.Me, 0, 32);
        var secondStart = rig.Next;
        rig.Emit(Input.Me, Loud, 10);
        var secondEnd = rig.Emit(Input.Me, 0, 1);
        rig.Emit(Input.Me, 0, 40);

        var utterances = await rig.FinishAsync();

        Assert.Equal(2, utterances.Count);
        Assert.Equal(new Utterance(Input.Me, startedAt, firstEnd, "first"), utterances[0]);
        Assert.Equal(new Utterance(Input.Me, secondStart, secondEnd, "second"), utterances[1]);
    }

    [Fact]
    public async Task Pause_OfHalfASecond_DoesNotSplit()
    {
        using var rig = new Rig("one run");
        var startedAt = rig.Next;
        rig.Emit(Input.Me, Loud, 10);
        rig.Emit(Input.Me, 0, 16);
        rig.Emit(Input.Me, Loud, 10);
        var endedAt = rig.Emit(Input.Me, 0, 1);
        rig.Emit(Input.Me, 0, 40);

        var utterances = await rig.FinishAsync();

        var utterance = Assert.Single(utterances);
        Assert.Equal(new Utterance(Input.Me, startedAt, endedAt, "one run"), utterance);
    }

    [Fact]
    public async Task Signals_NormalSpeech_RaiseSpeechStartedAndEndedWithTheSpeechTimes()
    {
        using var rig = new Rig("hello");
        var signals = new List<string>();
        rig.Transcriber.SpeechStarted += (input, at) => signals.Add($"start {input} {at}");
        rig.Transcriber.SpeechEnded += (input, at) => signals.Add($"end {input} {at}");
        var startedAt = rig.Next;
        rig.Emit(Input.Me, Loud, 10);
        var endedAt = rig.Emit(Input.Me, 0, 1);
        rig.Emit(Input.Me, 0, 40);

        await rig.FinishAsync();

        Assert.Equal(new[] { $"start Me {startedAt}", $"end Me {endedAt}" }, signals);
    }

    [Fact]
    public async Task CrossTalk_YesOverMe_GivesFirstPartThenOthersThenTheRest()
    {
        using var rig = new Rig("first part", "Yes", "the rest");
        var signals = new List<string>();
        rig.Transcriber.SpeechStarted += (input, at) => signals.Add($"start {input} {at}");
        rig.Transcriber.SpeechEnded += (input, at) => signals.Add($"end {input} {at}");

        var meStart = rig.Next;
        rig.Emit(Input.Me, Loud, 10);
        var cutAt = rig.Next;
        rig.Emit(Input.Others, Loud, 3);
        rig.Emit(Input.Me, Loud, 10);
        var othersEnd = rig.Next;
        rig.Emit(Input.Others, 0, 40);
        var meEnd = rig.Next;
        rig.Emit(Input.Me, 0, 40);

        var utterances = await rig.FinishAsync();

        Assert.Equal(3, utterances.Count);
        Assert.Equal(new Utterance(Input.Me, meStart, cutAt, "first part"), utterances[0]);
        Assert.Equal(new Utterance(Input.Others, cutAt, othersEnd, "Yes"), utterances[1]);
        Assert.Equal(Input.Me, utterances[2].Input);
        Assert.Equal(cutAt + 1, utterances[2].StartedAt);
        Assert.Equal(meEnd, utterances[2].EndedAt);
        Assert.Equal("the rest", utterances[2].Text);

        // The cut itself raises no speech-ended or speech-started signal.
        Assert.Equal(
            new[] { $"start Me {meStart}", $"start Others {cutAt}", $"end Others {othersEnd}", $"end Me {meEnd}" },
            signals);
    }

    [Fact]
    public async Task StuckVad_OneSecondOfQuiet_EndsTheUtteranceAndResetsTheRecognizer()
    {
        using var rig = new Rig("stuck");
        rig.Recognizer.IgnoreSilence = true;
        var ended = new List<long>();
        rig.Transcriber.SpeechEnded += (_, at) => ended.Add(at);
        var startedAt = rig.Next;
        var lastLoud = rig.Emit(Input.Me, Loud, 10);
        var endedAt = lastLoud + FrameTicks;
        // Zero amplitude, because the fake treats any nonzero sample as speech and would start a new Utterance after the Reset.
        rig.Emit(Input.Me, 0, 40);

        var utterances = await rig.FinishAsync();

        var utterance = Assert.Single(utterances);
        Assert.Equal(new Utterance(Input.Me, startedAt, endedAt, "stuck"), utterance);
        Assert.Equal(1, rig.Recognizer.ResetCount);
        Assert.Equal(new[] { endedAt }, ended);
    }

    [Fact]
    public async Task StuckVad_UnderOneSecondOfQuiet_DoesNotEndTheUtterance()
    {
        using var rig = new Rig("still going");
        rig.Recognizer.IgnoreSilence = true;
        var ended = new List<long>();
        rig.Transcriber.SpeechEnded += (_, at) => ended.Add(at);
        rig.Emit(Input.Me, Loud, 10);
        rig.Emit(Input.Me, Quiet, 20);

        var utterances = await rig.FinishAsync();

        Assert.Empty(utterances);
        Assert.Empty(ended);
        Assert.Equal(0, rig.Recognizer.ResetCount);
        Assert.Equal(0, rig.Recognizer.TranscribeCount);
    }

    [Fact]
    public async Task Speech_UnderAQuarterSecond_IsDroppedWithoutDecoding()
    {
        using var rig = new Rig("too short");
        rig.Emit(Input.Me, Loud, 7);
        rig.Emit(Input.Me, 0, 40);

        var utterances = await rig.FinishAsync();

        Assert.Empty(utterances);
        Assert.Equal(0, rig.Recognizer.TranscribeCount);
    }

    [Fact]
    public async Task QuietAudio_IsDroppedWithoutDecoding_WhileLoudAudioIsKept()
    {
        using var rig = new Rig("kept");
        rig.Emit(Input.Me, Quiet, 10);
        rig.Emit(Input.Me, 0, 40);
        rig.Emit(Input.Me, Loud, 10);
        rig.Emit(Input.Me, 0, 40);

        var utterances = await rig.FinishAsync();

        var utterance = Assert.Single(utterances);
        Assert.Equal("kept", utterance.Text);
        Assert.Equal(1, rig.Recognizer.TranscribeCount);
    }

    [Theory]
    [InlineData("[BLANK_AUDIO]")]
    [InlineData("(music)")]
    [InlineData("...")]
    public async Task NoiseMarkerText_IsDropped(string text)
    {
        using var rig = new Rig(text);
        rig.Emit(Input.Me, Loud, 10);
        rig.Emit(Input.Me, 0, 40);

        var utterances = await rig.FinishAsync();

        Assert.Empty(utterances);
    }

    [Fact]
    public async Task WordsWithANoiseMarker_AreKeptTrimmed()
    {
        using var rig = new Rig("  hello [SILENCE]  ");
        rig.Emit(Input.Me, Loud, 10);
        rig.Emit(Input.Me, 0, 40);

        var utterances = await rig.FinishAsync();

        var utterance = Assert.Single(utterances);
        Assert.Equal("hello [SILENCE]", utterance.Text);
    }

    [Fact]
    public async Task AudioLongerThanTwentyEightSeconds_IsDecodedInOverlappingWindows()
    {
        using var rig = new Rig();
        rig.Recognizer.OnTranscribe = _ => rig.Recognizer.TranscribeCount == 1 ? "one two three" : "three four";
        rig.Emit(Input.Me, Loud, 900);
        rig.Emit(Input.Me, 0, 40);

        var utterances = await rig.FinishAsync();

        var utterance = Assert.Single(utterances);
        Assert.Equal("one two three four", utterance.Text);
        Assert.Equal(2, rig.Recognizer.TranscribeCount);
        Assert.Equal(448000, rig.Recognizer.Audio[0].Length);
    }

    [Fact]
    public async Task Frames_BeforeStart_AreIgnored()
    {
        using var rig = new Rig(false, "after start");
        rig.Emit(Input.Me, Loud, 10);
        rig.Emit(Input.Me, 0, 40);
        await rig.Transcriber.Decoding;
        Assert.Equal(0, rig.Recognizer.TranscribeCount);

        rig.Transcriber.Start(rig.Recognizer);
        rig.Emit(Input.Me, Loud, 10);
        rig.Emit(Input.Me, 0, 40);

        var utterances = await rig.FinishAsync();

        var utterance = Assert.Single(utterances);
        Assert.Equal("after start", utterance.Text);
    }

    [Fact]
    public async Task OnCaptureStopped_ClosesTheOpenUtteranceAtTheLastFrameAndResetsTheRecognizer()
    {
        using var rig = new Rig("cut off");
        var ended = new List<long>();
        rig.Transcriber.SpeechEnded += (_, at) => ended.Add(at);
        var startedAt = rig.Next;
        rig.Emit(Input.Me, Loud, 10);
        var lastEnd = rig.Next;

        rig.Transcriber.OnCaptureStopped(Input.Me);

        var utterances = await rig.FinishAsync();
        Assert.Equal(1, rig.Recognizer.ResetCount);
        var utterance = Assert.Single(utterances);
        Assert.Equal(new Utterance(Input.Me, startedAt, lastEnd, "cut off"), utterance);
        Assert.Equal(new[] { lastEnd }, ended);

        rig.Transcriber.OnCaptureStopped(Input.Others);
        Assert.Equal(2, rig.Recognizer.ResetCount);
    }

    [Theory]
    [InlineData(new[] { "hello world" }, "hello world")]
    [InlineData(new[] { "one two three", "two three four" }, "one two three four")]
    [InlineData(new[] { "one two three", "THREE FOUR five" }, "one two three FOUR five")]
    [InlineData(new[] { "alpha beta", "beta gamma" }, "alpha beta gamma")]
    [InlineData(new[] { "alpha beta", "gamma delta" }, "alpha beta gamma delta")]
    [InlineData(new[] { "one", "one" }, "one")]
    public void JoinOverlappingParts_RemovesTheOverlappingWords(string[] parts, string expected)
    {
        Assert.Equal(expected, Transcriber.JoinOverlappingParts(parts));
    }

    [Fact]
    public async Task LoadAsync_DownloadsTheModelReportsProgressAndStartsTheRecognizer()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var files = new Dictionary<string, byte[]>
        {
            ["small.en-encoder.int8.onnx"] = new byte[4096],
            ["small.en-decoder.int8.onnx"] = new byte[4096],
            ["small.en-tokens.txt"] = new byte[4096],
            ["silero_vad.onnx"] = new byte[4096],
        };
        var transcriber = new Transcriber(new InlineMainThread(), new FakeTimeProvider(), NullLogger<Transcriber>.Instance);
        using var disposer = transcriber;
        var observed = new List<ModelDownload?>();
        var server = new FakeModelServer(files, () => observed.Add(transcriber.Download));
        using var http = new HttpClient(server);
        var models = new SpeechModels(home, http, NullLogger<SpeechModels>.Instance);
        var recognizer = new FakeSpeechRecognizer("first");
        SpeechModelFiles? created = null;

        await transcriber.LoadAsync(
            models,
            "small.en",
            modelFiles =>
            {
                created = modelFiles;
                return recognizer;
            },
            TestContext.Current.CancellationToken);

        Assert.Equal(models.Files("small.en"), created);
        Assert.Equal(4, server.Requests.Count);
        Assert.Contains(observed, report => report is { FileNumber: 1, FileCount: 4, ReceivedBytes: > 0 });
        Assert.Contains(observed, report => report is { FileNumber: 3, FileCount: 4, ReceivedBytes: > 0 });
        Assert.Null(transcriber.Problem);
        Assert.Null(transcriber.Download);

        var utterances = new List<Utterance>();
        transcriber.Transcribed += utterances.Add;
        var next = 0L;
        var frameTicks = AudioFrame.Length * 10_000_000L / AudioFrame.SampleRate;
        for (var index = 0; index < 50; index++)
        {
            var amplifying = index < 10;
            var samples = new float[AudioFrame.Length];
            if (amplifying)
            {
                Array.Fill(samples, 0.3f);
            }

            transcriber.Accept(Input.Me, new AudioFrame(next, samples, amplifying ? 0.3f : 0f));
            next += frameTicks;
        }

        await transcriber.Decoding;
        Assert.Equal("first", Assert.Single(utterances).Text);
    }

    [Fact]
    public async Task LoadAsync_DownloadFails_SetsProblemAndLeavesTheRecognizerUnstarted()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        using var http = new HttpClient(new FakeModelServer(new Dictionary<string, byte[]>()));
        var models = new SpeechModels(home, http, NullLogger<SpeechModels>.Instance);
        using var rig = new Rig(false, "never");
        var created = false;

        await rig.Transcriber.LoadAsync(
            models,
            "small.en",
            _ =>
            {
                created = true;
                return rig.Recognizer;
            },
            TestContext.Current.CancellationToken);

        Assert.False(created);
        Assert.NotNull(rig.Transcriber.Problem);
        Assert.Null(rig.Transcriber.Download);

        rig.Emit(Input.Me, Loud, 10);
        rig.Emit(Input.Me, 0, 40);
        var utterances = await rig.FinishAsync();
        Assert.Empty(utterances);
        Assert.Equal(0, rig.Recognizer.TranscribeCount);
    }

    // The clock, the Transcriber and the events it raises, with helpers that emit frames on a shared advancing clock.
    private sealed class Rig : IDisposable
    {
        private const long Frequency = 10_000_000;

        private const long FrameTicks = AudioFrame.Length * Frequency / AudioFrame.SampleRate;

        private readonly List<Utterance> _transcribed = [];

        public Rig(params string[] texts)
            : this(true, texts)
        {
        }

        public Rig(bool start, params string[] texts)
        {
            Recognizer = new FakeSpeechRecognizer(texts);
            Transcriber = new Transcriber(MainThread, Time, NullLogger<Transcriber>.Instance);
            if (start)
            {
                Transcriber.Start(Recognizer);
            }

            Transcriber.Transcribed += _transcribed.Add;
        }

        public FakeTimeProvider Time { get; } = new();

        public InlineMainThread MainThread { get; } = new();

        public FakeSpeechRecognizer Recognizer { get; set; }

        public Transcriber Transcriber { get; }

        public long Next { get; private set; }

        // Emits count frames back to back on the clock and returns the timestamp of the last one.
        public long Emit(Input input, float amplitude, int count)
        {
            long timestamp = 0;
            for (var index = 0; index < count; index++)
            {
                timestamp = Next;
                Next += FrameTicks;
                var samples = new float[AudioFrame.Length];
                if (amplitude != 0)
                {
                    for (var sample = 0; sample < samples.Length; sample++)
                    {
                        samples[sample] = sample % 2 == 0 ? amplitude : -amplitude;
                    }
                }

                Transcriber.Accept(input, new AudioFrame(timestamp, samples, MathF.Abs(amplitude)));
            }

            return timestamp;
        }

        public async Task<List<Utterance>> FinishAsync()
        {
            await Transcriber.Decoding;
            return _transcribed;
        }

        public void Dispose() => Transcriber.Dispose();
    }

    // Serves the bytes given for the last path segment of each URL, in two reads so progress is reported, calls back on each request, and
    // answers 404 for any other URL.
    private sealed class FakeModelServer(IReadOnlyDictionary<string, byte[]> files, Action? onRequest = null) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;
            Requests.Add(url);
            onRequest?.Invoke();
            var name = Path.GetFileName(request.RequestUri?.AbsolutePath ?? string.Empty);
            if (!files.TryGetValue(name, out var bytes))
            {
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StreamContent(new InMemoryStream(bytes)) });
        }
    }

    // A body that hands out one byte per read, so the downloader reports progress between reads.
    private sealed class InMemoryStream(byte[] bytes) : MemoryStream(bytes)
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (buffer.Length > 1)
            {
                buffer = buffer[..1];
            }

            return base.ReadAsync(buffer, cancellationToken);
        }
    }
}
