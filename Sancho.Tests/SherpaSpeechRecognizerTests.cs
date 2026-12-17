using System.Buffers.Binary;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Audio;
using Sancho.Speech;
using Sancho.Storage;

namespace Sancho.Tests;

// These run the real models in ~/.sancho/speech-models, which Sancho downloads on first start. They only read that folder, and they are
// skipped while no model is there.
public class SherpaSpeechRecognizerTests
{
    private const long Frequency = 10_000_000;

    private const string NoModelReason = "No speech model in ~/.sancho/speech-models; Sancho downloads it on first start.";

    [Fact]
    public void Transcribe_KnownWords_HearsBothPhrases()
    {
        var files = FindModel();
        if (files is null)
        {
            Assert.Skip(NoModelReason);
            return;
        }

        using var recognizer = new SherpaSpeechRecognizer(files, Frequency);

        var text = recognizer.Transcribe(ReadKnownWords());

        // Capitals and punctuation are left out of the comparison, since the model may write them differently.
        var words = new string(text.ToLowerInvariant().Where(character => char.IsLetter(character) || character == ' ').ToArray());
        Assert.Contains("red door", words);
        Assert.Contains("blue window", words);
    }

    [Fact]
    public void Detect_SpeechAfterHalfASecondOfSilence_ReportsItsStartThenItsEnd()
    {
        var files = FindModel();
        if (files is null)
        {
            Assert.Skip(NoModelReason);
            return;
        }

        using var recognizer = new SherpaSpeechRecognizer(files, Frequency);
        float[] audio = [.. new float[AudioFrame.SampleRate / 2], .. ReadKnownWords(), .. new float[AudioFrame.SampleRate * 3 / 2]];

        var changes = new List<SpeechChange>();
        for (var index = 0; index < audio.Length / AudioFrame.Length; index++)
        {
            var samples = audio[(index * AudioFrame.Length)..((index + 1) * AudioFrame.Length)];
            var timestamp = (long)index * AudioFrame.Length * Frequency / AudioFrame.SampleRate;
            var frame = new AudioFrame(timestamp, samples, samples.Max(sample => MathF.Abs(sample)));
            if (recognizer.Detect(Input.Me, frame) is { } change)
            {
                changes.Add(change);
            }
        }

        Assert.Contains(changes, change => change.Started);
        Assert.Contains(changes, change => !change.Started);
        Assert.True(changes[0].Started);
        Assert.False(changes[^1].Started);
        Assert.InRange(changes.First(change => change.Started).Timestamp, Frequency * 3 / 10, Frequency * 9 / 10);
    }

    // The data doesn't start at a fixed offset, so the data chunk is found by walking the RIFF chunks.
    private static float[] ReadKnownWords()
    {
        var bytes = File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Recordings", "known-words.wav"));
        Assert.Equal("RIFF", Encoding.ASCII.GetString(bytes, 0, 4));
        Assert.Equal("WAVE", Encoding.ASCII.GetString(bytes, 8, 4));

        int channels = 0, sampleRate = 0, bitsPerSample = 0;
        var offset = 12;
        while (offset + 8 <= bytes.Length)
        {
            var id = Encoding.ASCII.GetString(bytes, offset, 4);
            var size = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(offset + 4, 4));
            var body = offset + 8;
            if (id == "fmt ")
            {
                channels = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(body + 2, 2));
                sampleRate = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(body + 4, 4));
                bitsPerSample = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(body + 14, 2));
            }
            else if (id == "data")
            {
                Assert.Equal((1, 16000, 16), (channels, sampleRate, bitsPerSample));
                var samples = new float[Math.Min(size, bytes.Length - body) / 2];
                for (var index = 0; index < samples.Length; index++)
                {
                    samples[index] = BinaryPrimitives.ReadInt16LittleEndian(bytes.AsSpan(body + 2 * index, 2)) / 32768f;
                }

                return samples;
            }

            offset = body + size + (size & 1);
        }

        throw new InvalidDataException("known-words.wav has no data chunk.");
    }

    // The first of the models, smallest first, whose four files are all present. Computing the paths writes nothing.
    private static SpeechModelFiles? FindModel()
    {
        using var http = new HttpClient();
        var models = new SpeechModels(
            new SanchoHome(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".sancho")),
            http,
            NullLogger<SpeechModels>.Instance);
        foreach (var model in new[] { "base.en", "small.en", "medium.en" })
        {
            var files = models.Files(model);
            if (new[] { files.Encoder, files.Decoder, files.Tokens, files.Vad }.All(File.Exists))
            {
                return files;
            }
        }

        return null;
    }
}
