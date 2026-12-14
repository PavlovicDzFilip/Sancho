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

}
