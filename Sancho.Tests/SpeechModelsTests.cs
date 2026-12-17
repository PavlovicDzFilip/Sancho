using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Speech;
using Sancho.Storage;

namespace Sancho.Tests;

public class SpeechModelsTests
{
    private const string Folder = "sherpa-onnx-whisper-small.en";
    private const string EncoderName = "small.en-encoder.int8.onnx";
    private const string DecoderName = "small.en-decoder.int8.onnx";
    private const string TokensName = "small.en-tokens.txt";
    private const string VadName = "silero_vad.onnx";
    private const string TokensUrl = "https://huggingface.co/csukuangfj/sherpa-onnx-whisper-small.en/resolve/main/small.en-tokens.txt";
    private const string VadUrl = "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx";

    [Theory]
    [InlineData(null, "medium.en")]
    [InlineData("small.en", "small.en")]
    [InlineData("base.en", "base.en")]
    [InlineData("medium.en", "medium.en")]
    [InlineData("large", "medium.en")]
    [InlineData("Small.en", "medium.en")]
    public void Choose_ConfiguredModel_IsKeptOnlyWhenItIsKnown(string? configured, string expected)
    {
        Assert.Equal(expected, SpeechModels.Choose(configured));
    }

    [Fact]
    public void Files_SmallEn_GivesTheFourFilesInItsFolder()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        using var http = new HttpClient(new FakeModelServer(new Dictionary<string, byte[]>()));
        var folder = Path.Combine(home.Root, "speech-models", Folder);

        var files = new SpeechModels(home, http, NullLogger<SpeechModels>.Instance).Files("small.en");

        Assert.Equal(Path.Combine(folder, EncoderName), files.Encoder);
        Assert.Equal(Path.Combine(folder, DecoderName), files.Decoder);
        Assert.Equal(Path.Combine(folder, TokensName), files.Tokens);
        Assert.Equal(Path.Combine(folder, VadName), files.Vad);
    }

    [Fact]
    public void Url_WhisperFile_IsOnHuggingFace()
    {
        Assert.Equal(new Uri(TokensUrl), SpeechModels.Url("small.en", TokensName));
    }

    [Fact]
    public void Url_SileroVad_IsTheSherpaOnnxRelease()
    {
        Assert.Equal(new Uri(VadUrl), SpeechModels.Url("small.en", VadName));
    }

    [Fact]
    public void MoveOldModels_OnlyModelsExists_MovesItKeepingItsFiles()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var oldFolder = Path.Combine(home.Root, "models");
        Directory.CreateDirectory(Path.Combine(oldFolder, Folder));
        File.WriteAllText(Path.Combine(oldFolder, Folder, TokensName), "kept");
        using var http = new HttpClient(new FakeModelServer(new Dictionary<string, byte[]>()));

        new SpeechModels(home, http, NullLogger<SpeechModels>.Instance).MoveOldModels();

        Assert.False(Directory.Exists(oldFolder));
        Assert.Equal("kept", File.ReadAllText(Path.Combine(home.Root, "speech-models", Folder, TokensName)));
    }

    [Fact]
    public void MoveOldModels_SpeechModelsExistsAlready_LeavesBothFolders()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var oldFolder = Path.Combine(home.Root, "models");
        var speechFolder = Path.Combine(home.Root, "speech-models");
        Directory.CreateDirectory(oldFolder);
        File.WriteAllText(Path.Combine(oldFolder, "old.txt"), "old");
        Directory.CreateDirectory(speechFolder);
        File.WriteAllText(Path.Combine(speechFolder, "new.txt"), "new");
        using var http = new HttpClient(new FakeModelServer(new Dictionary<string, byte[]>()));

        new SpeechModels(home, http, NullLogger<SpeechModels>.Instance).MoveOldModels();

        Assert.Equal("old", File.ReadAllText(Path.Combine(oldFolder, "old.txt")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(speechFolder, "new.txt")));
    }

    [Fact]
    public void MoveOldModels_NeitherFolderExists_CreatesNothing()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        using var http = new HttpClient(new FakeModelServer(new Dictionary<string, byte[]>()));

        new SpeechModels(home, http, NullLogger<SpeechModels>.Instance).MoveOldModels();

        Assert.False(Directory.Exists(home.Root));
    }

    [Fact]
    public async Task EnsureAsync_TwoFilesPresent_DownloadsOnlyTheMissingTwoInOrder()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var folder = Path.Combine(home.Root, "speech-models", Folder);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, EncoderName), "encoder");
        File.WriteAllText(Path.Combine(folder, DecoderName), "decoder");
        var tokens = "served tokens"u8.ToArray();
        var vad = Enumerable.Range(0, 200_000).Select(index => (byte)index).ToArray();
        var server = new FakeModelServer(new Dictionary<string, byte[]> { [TokensUrl] = tokens, [VadUrl] = vad });
        using var http = new HttpClient(server);

        // Each report after the first read of a file: its .part file is there, and the file itself isn't yet.
        var duringDownload = new List<(bool PartExists, bool FileExists)>();
        var progress = new RecordingProgress(report =>
        {
            if (report.ReceivedBytes > 0)
            {
                var path = Path.Combine(folder, report.FileName);
                duringDownload.Add((File.Exists(path + ".part"), File.Exists(path)));
            }
        });

        var files = await new SpeechModels(home, http, NullLogger<SpeechModels>.Instance)
            .EnsureAsync("small.en", progress, TestContext.Current.CancellationToken);

        Assert.Equal(new[] { TokensUrl, VadUrl }, server.Requests);
        Assert.Equal("encoder", File.ReadAllText(files.Encoder));
        Assert.Equal(tokens, File.ReadAllBytes(files.Tokens));
        Assert.Equal(vad, File.ReadAllBytes(files.Vad));
        Assert.Empty(Directory.GetFiles(folder, "*.part"));

        Assert.Equal(new[] { TokensName, VadName }, progress.Reports.Select(report => report.FileName).Distinct());
        var tokenReports = progress.Reports.Where(report => report.FileName == TokensName).ToList();
        Assert.Equal(new ModelDownload(TokensName, 1, 2, 0, tokens.Length), tokenReports.First());
        Assert.Equal(new ModelDownload(TokensName, 1, 2, tokens.Length, tokens.Length), tokenReports.Last());
        var vadReports = progress.Reports.Where(report => report.FileName == VadName).ToList();
        Assert.Equal(new ModelDownload(VadName, 2, 2, 0, vad.Length), vadReports.First());
        Assert.Equal(new ModelDownload(VadName, 2, 2, vad.Length, vad.Length), vadReports.Last());

        Assert.NotEmpty(duringDownload);
        Assert.All(duringDownload, state =>
        {
            Assert.True(state.PartExists);
            Assert.False(state.FileExists);
        });
    }

    [Fact]
    public async Task EnsureAsync_ServerAnswers404_ThrowsAndLeavesNoFileBehind()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        using var http = new HttpClient(new FakeModelServer(new Dictionary<string, byte[]>()));
        var models = new SpeechModels(home, http, NullLogger<SpeechModels>.Instance);
        var files = models.Files("small.en");

        await Assert.ThrowsAsync<HttpRequestException>(
            () => models.EnsureAsync("small.en", null, TestContext.Current.CancellationToken));

        Assert.False(File.Exists(files.Encoder));
        Assert.False(File.Exists(files.Encoder + ".part"));
    }

    [Fact]
    public async Task EnsureAsync_AllFilesPresent_RequestsNothing()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var folder = Path.Combine(home.Root, "speech-models", Folder);
        Directory.CreateDirectory(folder);
        foreach (var name in new[] { EncoderName, DecoderName, TokensName, VadName })
        {
            File.WriteAllText(Path.Combine(folder, name), name);
        }

        var server = new FakeModelServer(new Dictionary<string, byte[]>());
        using var http = new HttpClient(server);
        var models = new SpeechModels(home, http, NullLogger<SpeechModels>.Instance);

        var files = await models.EnsureAsync("small.en", null, TestContext.Current.CancellationToken);

        Assert.Empty(server.Requests);
        Assert.Equal(models.Files("small.en"), files);
    }

    // Serves the bytes given for each URL and answers 404 for any other. It records every URL it is asked for.
    private sealed class FakeModelServer(IReadOnlyDictionary<string, byte[]> files) : HttpMessageHandler
    {
        public List<string> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var url = request.RequestUri?.ToString() ?? string.Empty;
            Requests.Add(url);
            var response = files.TryGetValue(url, out var bytes)
                ? new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(bytes) }
                : new HttpResponseMessage(HttpStatusCode.NotFound);
            return Task.FromResult(response);
        }
    }

    // Records each report as it comes, on the calling thread. Progress<T> would post them to the thread pool instead.
    private sealed class RecordingProgress(Action<ModelDownload>? onReport = null) : IProgress<ModelDownload>
    {
        public List<ModelDownload> Reports { get; } = [];

        public void Report(ModelDownload value)
        {
            Reports.Add(value);
            onReport?.Invoke(value);
        }
    }
}
