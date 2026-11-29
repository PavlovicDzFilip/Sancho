using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Mute as the user sees it: one history line per press, the persistent muted
/// indicator in place of the live meter, the mic-only hint gating, and the
/// repeat suppression in the key reader.
/// </summary>
[Collection("Console capture")]
public class MuteDisplayTests
{
    private static readonly ConsoleKeyInfo MuteKey = Key(ConsoleKey.F2);
    private static readonly ConsoleKeyInfo CtrlC = new('\u0003', ConsoleKey.C, false, false, true);

    private static ConsoleKeyInfo Key(ConsoleKey key, char ch = '\0') =>
        new(ch, key, shift: false, alt: false, control: false);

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
        AudioLevelMonitor? micMonitor = null,
        AudioSourceFactory? factory = null,
        Display? display = null)
    {
        display ??= new Display();
        var orchestrator = new Orchestrator(
            audioSourceFactory: factory!,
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
    public void FactoryOwnsTheMuteTheOrchestratorUses()
    {
        var display = new Display();
        var mute = new MicrophoneMute();
        var factory = new AudioSourceFactory(
            NullLoggerFactory.Instance, display, new AudioLevelMonitor(), mute);
        var (orchestrator, _) = Create([], factory: factory, display: display);

        orchestrator.HandleKey(MuteKey);

        Assert.True(factory.Mute.IsMuted);
    }

    [Fact]
    public void ToggleWritesExactlyOneHistoryLinePerPress()
    {
        var (orchestrator, _) = Create([]);
        var clock = 0L;
        orchestrator.Clock = () => clock;

        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            orchestrator.HandleKey(MuteKey);
            clock = Orchestrator.MuteRepeatWindowMilliseconds + 1;
            orchestrator.HandleKey(MuteKey);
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
    public void HeldMuteKeyWritesOneLine()
    {
        var (orchestrator, _) = Create([]);
        var clock = 0L;
        orchestrator.Clock = () => clock;

        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            // A held key repeats every ~500 ms, each longer than it takes to
            // cross the 700 ms window measured from the *previous* event — the
            // window must slide, or a repeat at ~1000 ms toggles again.
            foreach (var tick in new long[] { 0, 500, 1000, 1500, 2000 })
            {
                clock = tick;
                orchestrator.HandleKey(MuteKey);
            }
        }
        finally
        {
            System.Console.SetOut(original);
        }

        var text = output.ToString();
        Assert.Equal(1, Count(text, "🔇 Microphone muted"));
        Assert.Equal(0, Count(text, "🎤 Microphone active"));
    }

    [Fact]
    public void MuteKeyTogglesAndOtherKeysDoNot()
    {
        var (orchestrator, display) = Create([]);

        orchestrator.HandleKey(MuteKey);
        Assert.Contains("🔇 muted", display.Transcript.LastMeters);

        foreach (var key in new[]
                 {
                     Key(ConsoleKey.A, 'a'), Key(ConsoleKey.Escape),
                     Key(ConsoleKey.Enter), Key(ConsoleKey.Backspace),
                 })
        {
            Assert.True(orchestrator.HandleKey(key));
            Assert.Contains("🔇 muted", display.Transcript.LastMeters);
        }
    }

    [Fact]
    public void ControlCArmsThenQuitsWithoutTogglingMute()
    {
        var (orchestrator, display) = Create([]);
        var clock = 0L;
        orchestrator.Clock = () => clock;

        // With no agent there is no turn: the first press arms the quit and the
        // second inside the window stops the run.
        Assert.True(orchestrator.HandleKey(CtrlC));
        clock = 1_000;
        Assert.False(orchestrator.HandleKey(CtrlC));

        orchestrator.RenderStatus();
        Assert.DoesNotContain("🔇 muted", display.Transcript.LastMeters);
    }

    [Fact]
    public void MutedStatusReplacesTheMicMeter()
    {
        var (orchestrator, display) = Create([]);

        orchestrator.HandleKey(MuteKey);

        var status = display.Transcript.LastMeters!;
        Assert.Contains("🔇 muted", status);
        Assert.DoesNotContain("mic: [", status);
    }

    [Fact]
    public void MeetingMutedStatusKeepsTheOthersMeter()
    {
        var (orchestrator, display) = Create(["--meeting"]);

        orchestrator.HandleKey(MuteKey);

        var status = display.Transcript.LastMeters!;
        Assert.Contains("me: 🔇 muted", status);
        Assert.Contains("others: [", status);
    }

    [Fact]
    public void MutedHintNeverInvitesSpeech()
    {
        var (orchestrator, display) = Create([]);

        orchestrator.HandleKey(MuteKey);

        Assert.Contains("muted", display.Transcript.LastHint);
        Assert.DoesNotContain("Start talking", display.Transcript.LastHint);
    }

    [Fact]
    public async Task LateMicActivityKeepsTheMutedHint()
    {
        var (orchestrator, display) = Create([]);
        orchestrator.HandleKey(MuteKey);

        await Drive(orchestrator, new TranscriptionEvent.SpeechDetected(true));
        Assert.Contains("muted", display.Transcript.LastHint);

        await Drive(orchestrator, new TranscriptionEvent.Decoding(true));
        Assert.Contains("muted", display.Transcript.LastHint);
    }

    [Fact]
    public async Task LateOthersActivityStillNamesOthersWhileMuted()
    {
        var (orchestrator, display) = Create(["--meeting"]);
        orchestrator.HandleKey(MuteKey);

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
        var keyClock = 0L;
        orchestrator.Clock = () => keyClock;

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

            orchestrator.HandleKey(MuteKey);
            Assert.DoesNotContain("full scale", output.ToString());
            Assert.Contains("🔇 muted", display.Transcript.LastMeters);
            Assert.DoesNotContain("mic: [", display.Transcript.LastMeters);

            keyClock = Orchestrator.MuteRepeatWindowMilliseconds + 1;
            orchestrator.HandleKey(MuteKey);
        }
        finally
        {
            System.Console.SetOut(original);
        }

        Assert.Contains("full scale", output.ToString());
    }
}
