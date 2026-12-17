using Microsoft.Extensions.Logging;
using Sancho.Storage;

namespace Sancho.Speech;

internal sealed class SpeechModels(SanchoHome home, HttpClient http, ILogger<SpeechModels> logger)
{
    public const string DefaultModel = "medium.en";

    public static readonly IReadOnlyList<string> Models = ["medium.en", "small.en", "base.en"];

    private const string VadFileName = "silero_vad.onnx";

    private const int BufferSize = 81920;

    public static string Choose(string? configured) => configured is not null && Models.Contains(configured) ? configured : DefaultModel;

    public void MoveOldModels()
    {
        if (Directory.Exists(home.OldModelsDirectory) && !Directory.Exists(home.SpeechModelsDirectory))
        {
            Directory.Move(home.OldModelsDirectory, home.SpeechModelsDirectory);
            logger.LogInformation("Renamed {OldDirectory} to {SpeechModelsDirectory}", home.OldModelsDirectory, home.SpeechModelsDirectory);
        }
    }

    public SpeechModelFiles Files(string model)
    {
        var folder = ModelFolder(model);
        return new SpeechModelFiles(
            Path.Combine(folder, $"{model}-encoder.int8.onnx"),
            Path.Combine(folder, $"{model}-decoder.int8.onnx"),
            Path.Combine(folder, $"{model}-tokens.txt"),
            Path.Combine(folder, VadFileName));
    }

    internal static Uri Url(string model, string fileName) => fileName == VadFileName
        ? new Uri($"https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/{VadFileName}")
        : new Uri($"https://huggingface.co/csukuangfj/sherpa-onnx-whisper-{model}/resolve/main/{fileName}");

    // Downloads the missing files one at a time, in the order encoder, decoder, tokens, VAD. Files already there are not requested.
    public async Task<SpeechModelFiles> EnsureAsync(string model, IProgress<ModelDownload>? progress, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(ModelFolder(model));
        var files = Files(model);
        var missing = new[] { files.Encoder, files.Decoder, files.Tokens, files.Vad }.Where(path => !File.Exists(path)).ToList();
        for (var index = 0; index < missing.Count; index++)
        {
            await DownloadAsync(model, missing[index], index + 1, missing.Count, progress, cancellationToken);
        }

        return files;
    }

    private string ModelFolder(string model) => Path.Combine(home.SpeechModelsDirectory, $"sherpa-onnx-whisper-{model}");

    private async Task DownloadAsync(
        string model, string path, int fileNumber, int fileCount, IProgress<ModelDownload>? progress, CancellationToken cancellationToken)
    {
        var fileName = Path.GetFileName(path);
        var partPath = path + ".part";
        var url = Url(model, fileName);
        logger.LogInformation("Downloading {Url} to {Path}", url, path);
        try
        {
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
            response.EnsureSuccessStatusCode();
            var totalBytes = response.Content.Headers.ContentLength;
            await using var source = await response.Content.ReadAsStreamAsync(cancellationToken);
            await using (var target = File.Create(partPath))
            {
                var buffer = new byte[BufferSize];
                long receivedBytes = 0;
                progress?.Report(new ModelDownload(fileName, fileNumber, fileCount, receivedBytes, totalBytes));
                int read;
                while ((read = await source.ReadAsync(buffer, cancellationToken)) > 0)
                {
                    await target.WriteAsync(buffer.AsMemory(0, read), cancellationToken);
                    receivedBytes += read;
                    progress?.Report(new ModelDownload(fileName, fileNumber, fileCount, receivedBytes, totalBytes));
                }
            }

            File.Move(partPath, path, overwrite: true);
        }
        catch
        {
            TryDeletePart(partPath);
            throw;
        }

        logger.LogInformation("Downloaded {Path}", path);
    }

    private static void TryDeletePart(string partPath)
    {
        try
        {
            File.Delete(partPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            // The next download of this file overwrites a .part file left behind, so a failure to delete it doesn't matter.
        }
    }
}
