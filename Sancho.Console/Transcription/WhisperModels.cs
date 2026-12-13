namespace Sancho.Console.Transcription;

public sealed record WhisperModelSpec(
    string Size,
    string ModelDirName,
    string BaseUrl,
    string EncoderFile,
    string DecoderFile,
    string TokensFile)
{
    public string EncoderUrl => BaseUrl + EncoderFile;
    public string DecoderUrl => BaseUrl + DecoderFile;
    public string TokensUrl => BaseUrl + TokensFile;
}

public static class WhisperModels
{
    public const string DefaultSize = "medium";


    public static readonly string[] SupportedSizes = ["tiny", "base", "small", "medium"];

    public static readonly WhisperModelSpec Tiny = New("tiny");
    public static readonly WhisperModelSpec Base = New("base");
    public static readonly WhisperModelSpec Small = New("small");
    public static readonly WhisperModelSpec Medium = New("medium");

    private static WhisperModelSpec New(string size) => new(
        size,
        $"sherpa-onnx-whisper-{size}.en",
        $"https://huggingface.co/csukuangfj/sherpa-onnx-whisper-{size}.en/resolve/main/",
        $"{size}.en-encoder.int8.onnx",
        $"{size}.en-decoder.int8.onnx",
        $"{size}.en-tokens.txt");


    public static WhisperModelSpec? TryGet(string size) => size.ToLowerInvariant() switch
    {
        "tiny" => Tiny,
        "base" => Base,
        "small" => Small,
        "medium" => Medium,
        _ => null
    };
}