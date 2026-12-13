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
