namespace Sancho.Speech;

// The four files of one speech model, as full paths.
internal sealed record SpeechModelFiles(string Encoder, string Decoder, string Tokens, string Vad);
