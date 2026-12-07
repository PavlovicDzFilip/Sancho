using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Meeting mode shows a live meter for each stream: the microphone and the
/// system output each react to their own audio and are labelled with the
/// shared Me/Others vocabulary. Single-stream mode keeps the lone "mic:" meter.
/// </summary>
public class MeetingMeterTests
{
    private static byte[] SignalChunk()
    {
        var chunk = new byte[2400 * 2];
        for (var i = 0; i < 2400; i++)
        {
            chunk[i * 2] = 0xFF;
            chunk[i * 2 + 1] = 0x7F;
        }

        return chunk;
    }

    private static void Publish(AudioLevelMonitor monitor, byte[] chunk)
    {
        var channel = Channel.CreateUnbounded<byte[]>();
        new LevelTrackedWriter(channel.Writer, monitor).TryWrite(chunk);
    }

    private static (Orchestrator Orchestrator, Display Display, AudioLevelMonitor Mic) Create(
        string[] args,
        bool subscribesToOthers = false)
    {
        var display = new Display();
        var mic = new AudioLevelMonitor();
        var orchestrator = OrchestratorTestSeams.Create(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse(args),
            agentService: null,
            display: display,
            micMonitor: mic,
            logger: NullLogger<Orchestrator>.Instance,
            subscribesToOthers: subscribesToOthers);
        return (orchestrator, display, mic);
    }

    [Fact]
    public void OthersSignalHasItsOwnMeter()
    {
        var (orchestrator, display, _) = Create([], subscribesToOthers: true);

        Publish(orchestrator.OthersMonitor, SignalChunk());
        orchestrator.RenderStatus();

        var status = display.Transcript.LastStatus!;
        Assert.Contains($"me: {Orchestrator.LevelMeter(0)}", status);
        Assert.Contains($"others: {Orchestrator.LevelMeter(1)}", status);
    }

    [Fact]
    public void MicrophoneSignalLeavesOthersMeterEmpty()
    {
        var (orchestrator, display, mic) = Create([], subscribesToOthers: true);

        Publish(mic, SignalChunk());
        orchestrator.RenderStatus();

        var status = display.Transcript.LastStatus!;
        Assert.Contains($"me: {Orchestrator.LevelMeter(1)}", status);
        Assert.Contains($"others: {Orchestrator.LevelMeter(0)}", status);
    }

    [Fact]
    public void MeetingStatusUsesMeAndOthersLabels()
    {
        var (orchestrator, display, _) = Create([], subscribesToOthers: true);

        orchestrator.RenderStatus();

        var status = display.Transcript.LastStatus!;
        Assert.Contains("me:", status);
        Assert.Contains("others:", status);
        Assert.DoesNotContain("mic:", status);
    }

    [Fact]
    public void SingleStreamModeShowsOnlyTheMicMeter()
    {
        var (orchestrator, display, _) = Create([]);

        orchestrator.RenderStatus();

        var status = display.Transcript.LastStatus!;
        Assert.Contains("mic:", status);
        Assert.DoesNotContain("others:", status);
        Assert.DoesNotContain("me:", status);
    }
}
