using Microsoft.Extensions.Logging;
using Sancho.Console.Config;

namespace Sancho.Console.Transcription;

public sealed class LocalSttModels(ILogger<LocalSttModels> logger, WhisperModelSpec spec)
{
    public WhisperModelSpec Spec { get; } = spec;


    public const string SileroVadFileName = "silero_vad.onnx";

    private const string VadUrl =
        "https://github.com/k2-fsa/sherpa-onnx/releases/download/asr-models/silero_vad.onnx";


    private const string SupersededModelDirName = "sherpa-onnx-zipformer-en-2023-06-26";


    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromMinutes(30) };

    private (string File, string Url)[] Files =>
    [
        (Spec.EncoderFile, Spec.EncoderUrl),
        (Spec.DecoderFile, Spec.DecoderUrl),
        (Spec.TokensFile, Spec.TokensUrl),
        (SileroVadFileName, VadUrl)
    ];


    public async Task<string?> EnsureDownloadedAsync(CancellationToken ct)
    {
        var dir = Path.Combine(SanchoPaths.SpeechModelsDir, Spec.ModelDirName);
        Directory.CreateDirectory(dir);

        var files = Files;
        for (var i = 0; i < files.Length; i++)
        {
            var (file, url) = files[i];
            var path = Path.Combine(dir, file);
            if (File.Exists(path) && new FileInfo(path).Length > 0)
                continue;

            logger.LogInformation(
                "Downloading speech model {Index}/{Count}: {File}…", i + 1, files.Length, file);
            var partPath = path + ".part";
            try
            {
                await using (var source = await Http.GetStreamAsync(url, ct))
                await using (var target = new FileStream(partPath, FileMode.Create, FileAccess.Write))
                    await source.CopyToAsync(target, ct);
                File.Move(partPath, path, overwrite: true);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or TaskCanceledException)
            {
                TryDelete(partPath);
                if (ct.IsCancellationRequested)
                    throw;
                logger.LogError("Could not download {File}: {Message}", file, ex.Message);
                return null;
            }
        }

        TryDeleteSupersededModel();
        return dir;
    }


    private static void TryDeleteSupersededModel()
    {
        try
        {
            var old = Path.Combine(SanchoPaths.SpeechModelsDir, SupersededModelDirName);
            if (Directory.Exists(old))
                Directory.Delete(old, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }
}