using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The redirected contract: help once, an event line once, status only when its
/// text changes, and never the pending marker, live partial or live meter.
/// </summary>
[Collection("Console capture")]
public class PlainOutputTests
{
    [Fact]
    public void HelpPrintsOnceAtStartup()
    {
        using var writer = new StringWriter();
        var output = new PlainOutput(writer);

        output.Help(["Sancho", "Flags"]);
        output.Help(["Sancho", "Flags"]);

        Assert.Equal($"Sancho{Environment.NewLine}Flags{Environment.NewLine}", writer.ToString());
    }

    [Fact]
    public void ChatPrintsEachEventOnce()
    {
        using var writer = new StringWriter();
        var output = new PlainOutput(writer);

        output.Line("alpha");
        output.Line("alpha");

        Assert.Equal($"alpha{Environment.NewLine}alpha{Environment.NewLine}", writer.ToString());
    }

    [Fact]
    public void StatusPrintsOnlyWhenItsTextChanges()
    {
        using var writer = new StringWriter();
        var output = new PlainOutput(writer);

        output.Status("transcription: connected");
        output.Status("transcription: connected");

        Assert.Equal($"transcription: connected{Environment.NewLine}", writer.ToString());
    }

    [Fact]
    public void MutedStatusPrintsWhenItChanges()
    {
        using var writer = new StringWriter();
        var output = new PlainOutput(writer);

        output.Status("transcription: connected");
        output.Status("transcription: connected   mic: 🔇 muted");

        var text = writer.ToString();
        Assert.Equal(2, Count(text, "transcription: connected"));
        Assert.Equal(1, Count(text, "transcription: connected   mic: 🔇 muted"));
    }

    [Fact]
    public void MicrophoneMutedPlainStatusIsUnchanged()
    {
        using var writer = new StringWriter();
        var display = new Display(writer, () => (80, 24), OutputMode.Plain, () => false);
        var orchestrator = Create(display, []);

        orchestrator.HandleCommand(new InputCommand.ToggleMicMute());

        var text = writer.ToString();
        Assert.Contains("   mic: 🔇 muted", text);
        Assert.DoesNotContain("others:", text);
        Assert.False(text.Contains('\e'), text);
    }

    [Fact]
    public void MeetingOthersMutedPlainStatusNamesOthers()
    {
        using var writer = new StringWriter();
        var display = new Display(writer, () => (80, 24), OutputMode.Plain, () => false);
        var orchestrator = Create(display, [], subscribesToOthers: true);

        orchestrator.HandleCommand(new InputCommand.ToggleOthersMute());

        var text = writer.ToString();
        Assert.Contains("   others: 🔇 muted", text);
        Assert.DoesNotContain("others: [", text);
        Assert.False(text.Contains('\e'), text);
    }

    private static Orchestrator Create(
        Display display,
        string[] args,
        bool subscribesToOthers = false) => OrchestratorTestSeams.Create(
        audioSourceFactory: null!,
        transcriptionService: null!,
        cliArgs: CliArgs.Parse(args),
        agentService: null,
        display: display,
        micMonitor: new AudioLevelMonitor(),
        logger: NullLogger<Orchestrator>.Instance,
        subscribesToOthers: subscribesToOthers);

    [Fact]
    public void PendingAndLiveTextAreNeverPrinted()
    {
        var display = new Display();
        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            display.Transcript.Set(
                [new Display.TranscriptLine("pending")], currentDelta: "live partial");
        }
        finally
        {
            System.Console.SetOut(original);
        }

        Assert.Equal("", output.ToString());
    }

    [Fact]
    public void MeterIsNeverEmitted()
    {
        var display = new Display();
        var orchestrator = OrchestratorTestSeams.Create(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse([]),
            agentService: null,
            display: display,
            micMonitor: new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance);

        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            orchestrator.RenderStatus();
        }
        finally
        {
            System.Console.SetOut(original);
        }

        Assert.DoesNotContain("mic: [", output.ToString());
    }

    [Fact]
    public void OutputContainsNoEscapeByte()
    {
        using var writer = new StringWriter();
        var output = new PlainOutput(writer);

        output.Line("\e[31mred\e[0m");

        Assert.False(writer.ToString().Contains('\e'), writer.ToString());
        Assert.Contains("red", writer.ToString());
    }

    [Fact]
    public void DonePrintsOnce()
    {
        using var writer = new StringWriter();
        var output = new PlainOutput(writer);

        output.Done();
        output.Done();

        Assert.Equal(1, Count(writer.ToString(), "✅ Done."));
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }
}
