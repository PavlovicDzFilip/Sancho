using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Sancho.Console.Orchestration;
using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Mute as the user sees it: one history line per press, the persistent muted
/// indicator in place of the live meter, and the mic-only hint gating. The
/// held-key repeat window lives in <see cref="KeyboardInputTests"/>.
/// </summary>
[Collection("Console capture")]
public class MuteDisplayTests
{
    private static byte[] RailSignal()
    {
        var chunk = new byte[2400 * 2];
        for (var i = 0; i < 2400; i++)
        {
            chunk[i * 2] = 0xFF;
            chunk[i * 2 + 1] = 0x7F;
        }

        return chunk;
    }

    private static (Orchestrator Orchestrator, Display Display) Create(
        string[] args,
        AudioLevelMonitor? micMonitor = null)
    {
        var display = new Display();
        var orchestrator = new Orchestrator(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse(args),
            agentService: null,
            display: display,
            micMonitor: micMonitor ?? new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance);
        return (orchestrator, display);
    }

    private static async Task Drive(Orchestrator orchestrator, params TranscriptionEvent[] events)
    {
        using var lifetime = new CancellationTokenSource();
        await orchestrator.ConsumeTranscriptionEvents(Scripted(events), lifetime, lifetime.Token);
    }

    private static async IAsyncEnumerable<TranscriptionEvent> Scripted(
        TranscriptionEvent[] events, [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var evt in events)
        {
            ct.ThrowIfCancellationRequested();
            yield return evt;
        }

        await Task.CompletedTask;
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

    [Fact]
    public void ToggleWritesExactlyOneHistoryLinePerPress()
    {
        var (orchestrator, _) = Create([]);

        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            orchestrator.HandleCommand(new InputCommand.ToggleMute());
            orchestrator.HandleCommand(new InputCommand.ToggleMute());
        }
        finally
        {
            System.Console.SetOut(original);
        }

        var text = output.ToString();
        Assert.Equal(1, Count(text, "🔇 Microphone muted"));
        Assert.Equal(1, Count(text, "🎤 Microphone active"));
    }

    [Fact]
    public void ToggleMuteTogglesMute()
    {
        var (orchestrator, display) = Create([]);

        orchestrator.HandleCommand(new InputCommand.ToggleMute());
        Assert.Contains("🔇 muted", display.Transcript.LastStatus);
    }

    [Fact]
    public void ControlCArmsThenQuitsWithoutTogglingMute()
    {
        var (orchestrator, display) = Create([]);
        var clock = 0L;
        orchestrator.Clock = () => clock;

        // With no agent there is no turn: the first press arms the quit and the
        // second inside the window stops the run.
        Assert.True(orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));
        clock = 1_000;
        Assert.False(orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        orchestrator.RenderStatus();
        Assert.DoesNotContain("🔇 muted", display.Transcript.LastStatus);
    }

    [Fact]
    public void MutedStatusReplacesTheMicMeter()
    {
        var (orchestrator, display) = Create([]);

        orchestrator.HandleCommand(new InputCommand.ToggleMute());

        var status = display.Transcript.LastStatus!;
        Assert.Contains("🔇 muted", status);
        Assert.DoesNotContain("mic: [", status);
    }

    [Fact]
    public void MeetingMutedStatusKeepsTheOthersMeter()
    {
        var (orchestrator, display) = Create(["--meeting"]);

        orchestrator.HandleCommand(new InputCommand.ToggleMute());

        var status = display.Transcript.LastStatus!;
        Assert.Contains("me: 🔇 muted", status);
        Assert.Contains("others: [", status);
    }

    [Fact]
    public void MutedHintNeverInvitesSpeech()
    {
        var (orchestrator, display) = Create([]);

        orchestrator.HandleCommand(new InputCommand.ToggleMute());

        Assert.Contains("muted", display.Transcript.LastHint);
        Assert.DoesNotContain("Start talking", display.Transcript.LastHint);
    }

    [Fact]
    public async Task LateMicActivityKeepsTheMutedHint()
    {
        var (orchestrator, display) = Create([]);
        orchestrator.HandleCommand(new InputCommand.ToggleMute());

        await Drive(orchestrator, new TranscriptionEvent.SpeechDetected(true));
        Assert.Contains("muted", display.Transcript.LastHint);

        await Drive(orchestrator, new TranscriptionEvent.Decoding(true));
        Assert.Contains("muted", display.Transcript.LastHint);
    }

    [Fact]
    public async Task LateOthersActivityStillNamesOthersWhileMuted()
    {
        var (orchestrator, display) = Create(["--meeting"]);
        orchestrator.HandleCommand(new InputCommand.ToggleMute());

        await Drive(orchestrator, new TranscriptionEvent.SpeechDetected(false));
        Assert.Equal("🔊 Others — listening; I'll transcribe when they pause",
            display.Transcript.LastHint);

        await Drive(orchestrator, new TranscriptionEvent.Decoding(false));
        Assert.Equal("⏳ Transcribing Others…", display.Transcript.LastHint);
    }

    [Fact]
    public void LoudMicSignalWhileMutedDoesNotWarnButResumesOnUnmute()
    {
        var monitorClock = 0L;
        var mic = new AudioLevelMonitor(() => monitorClock);
        var (orchestrator, display) = Create([], mic);

        // Ten seconds of rail samples make IsClipped true — but do not render
        // yet: RenderStatus latches _clipWarned, which would defeat the test.
        for (; monitorClock <= 10_100; monitorClock += 100)
            mic.Update(RailSignal());
        Assert.True(mic.IsClipped, "precondition: the mic must be clipping before muting");

        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);

            orchestrator.HandleCommand(new InputCommand.ToggleMute());
            Assert.DoesNotContain("full scale", output.ToString());
            Assert.Contains("🔇 muted", display.Transcript.LastStatus);
            Assert.DoesNotContain("mic: [", display.Transcript.LastStatus);

            orchestrator.HandleCommand(new InputCommand.ToggleMute());
        }
        finally
        {
            System.Console.SetOut(original);
        }

        Assert.Contains("full scale", output.ToString());
    }
}
