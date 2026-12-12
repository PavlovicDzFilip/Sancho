using System.CommandLine;

namespace Sancho.Console.Cli;

/// <summary>Generated command help, supplemental usage notes, and the public version.</summary>
public static class HelpText
{
    /// <summary>Compile-time version metadata remains available under NativeAOT.</summary>
    public const string Version = "0.1.0";

    public static string Render()
    {
        using var output = new StringWriter();
        CliSchema.CreateCommand().Parse(["--help"], CliSchema.ParserConfiguration())
            .Invoke(new InvocationConfiguration { Output = output, Error = output });
        return output.ToString() + Environment.NewLine + Notes + Environment.NewLine;
    }

    private const string Notes = """
        Transcription:
          On-device speech-to-text via sherpa-onnx Whisper; audio stays on this machine.
          Model size can be selected with --model or the model key in ~/.sancho/config.json.

        Agents:
          Use New Agent to choose a backend and working directory. Enable Meeting for an agent
          to receive system audio alongside the microphone, labeled Me/Others.

        Capture:
          Linux requires ffmpeg; meeting capture also needs PulseAudio/PipeWire.
          System audio capture is supported on Windows and Linux; macOS is not supported.
        """;
}
