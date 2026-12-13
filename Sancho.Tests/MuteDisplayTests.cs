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
/// Mute as the user sees it: one history line per press, each stream's
/// persistent muted indicator in place of its live meter, the four-state
/// meeting hint, and no effect outside meeting mode. The held-key repeat
/// window lives in <see cref="KeyboardInputTests"/>.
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
        AudioLevelMonitor? micMonitor = null,
        bool subscribesToOthers = false)
    {
        var display = new Display();
        var orchestrator = OrchestratorTestSeams.Create(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse(args),
            agentService: null,
            display: display,
            micMonitor: micMonitor ?? new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance,
            subscribesToOthers: subscribesToOthers);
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
            orchestrator.HandleCommand(new InputCommand.ToggleMicMute());
            orchestrator.HandleCommand(new InputCommand.ToggleMicMute());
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
    public void MicMuteTogglesMicMute()
    {
        var (orchestrator, display) = Create([]);

        orchestrator.HandleCommand(new InputCommand.ToggleMicMute());
        Assert.Contains("🔇 muted", display.Transcript.LastStatus);
    }

    [Fact]
    public void ControlCArmsThenQuitsWithoutTogglingMute()
    {
        var (orchestrator, display) = Create([]);
        var clock = new ManualClock();
        orchestrator.Clock = clock.Read;

        // With no agent there is no turn: the first press arms the quit and the
        // second inside the window stops the run.
        Assert.True(orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));
        clock.Now = 1_000;
        Assert.False(orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        orchestrator.RenderStatus();
        Assert.DoesNotContain("🔇 muted", display.Transcript.LastStatus);
    }

    [Fact]
    public void ControlCOnSelectedOnlyArmsSelected()
    {
        var descriptors = new[]
        {
            new AgentDescriptor("one", 1, "one"),
            new AgentDescriptor("two", 2, "two"),
        };
        var display = new Display(descriptors, new StringWriter(), () => (80, 24), OutputMode.Plain, () => false);
        var factory = new DelegatingLoggerFactory(NullLogger<Orchestrator>.Instance);
        var workspaces = descriptors
            .Select((descriptor, index) => OrchestratorTestSeams.CreateWorkspace(
                CliArgs.Parse([]), null, display, new AudioLevelMonitor(), null, factory,
                id: descriptor.Id, number: index + 1, displayName: descriptor.DisplayName))
            .ToArray();
        var orchestrator = OrchestratorTestSeams.CreateWithWorkspaces(
            null!, null!, CliArgs.Parse([]), workspaces, display, new AudioLevelMonitor(),
            NullLogger<Orchestrator>.Instance);
        display.SelectAgent("two");
        var clock = new ManualClock();
        orchestrator.Clock = clock.Read;

        Assert.True(orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));
        Assert.Contains("Nothing to interrupt", OrchestratorTestSeams.History(display));

        display.SelectAgent("one");
        Assert.DoesNotContain("Nothing to interrupt", OrchestratorTestSeams.History(display));
    }

    [Fact]
    public void MutedStatusReplacesTheMicMeter()
    {
        var (orchestrator, display) = Create([]);

        orchestrator.HandleCommand(new InputCommand.ToggleMicMute());

        var status = display.Transcript.LastStatus!;
        Assert.Contains("🔇 muted", status);
        Assert.DoesNotContain("mic: [", status);
    }

    [Fact]
    public void MeetingMutedStatusKeepsTheOthersMeter()
    {
        var (orchestrator, display) = Create([], subscribesToOthers: true);

        orchestrator.HandleCommand(new InputCommand.ToggleMicMute());

        var status = display.Transcript.LastStatus!;
        Assert.Contains("me: 🔇 muted", status);
        Assert.Contains("others: [", status);
    }

    [Fact]
    public void ToggleOthersWritesExactlyOneHistoryLinePerPress()
    {
        var (orchestrator, _) = Create([], subscribesToOthers: true);

        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            orchestrator.HandleCommand(new InputCommand.ToggleOthersMute());
            orchestrator.HandleCommand(new InputCommand.ToggleOthersMute());
        }
        finally
        {
            System.Console.SetOut(original);
        }

        var text = output.ToString();
        Assert.Equal(1, Count(text, "🔇 Others muted"));
        Assert.Equal(1, Count(text, "🔊 Others active"));
    }

    [Theory]
    [InlineData(false, false, "🎤 Me · 🔊 Others — listening…")]
    [InlineData(true, false, "🔇 Me muted — 🔊 Others still listening (F2 to unmute)")]
    [InlineData(false, true, "🔊 Others muted — 🎤 Me still listening (F3 to unmute)")]
    [InlineData(true, true, "🔇 Me and 🔊 Others muted (F2/F3 to unmute)")]
    public async Task MeetingMuteStatesComposeStatusAndHint(
        bool micMuted, bool othersMuted, string expectedHint)
    {
        var (orchestrator, display) = Create([], subscribesToOthers: true);

        // Render the live idle state first so the neither-muted row has a
        // status and hint to assert against.
        await Drive(orchestrator, new TranscriptionEvent.Connected());

        if (micMuted)
            orchestrator.HandleCommand(new InputCommand.ToggleMicMute());
        if (othersMuted)
            orchestrator.HandleCommand(new InputCommand.ToggleOthersMute());

        var status = display.Transcript.LastStatus!;
        Assert.Equal(micMuted, status.Contains("me: 🔇 muted"));
        Assert.Equal(othersMuted, status.Contains("others: 🔇 muted"));
        Assert.Equal(!micMuted, status.Contains("me: ["));
        Assert.Equal(!othersMuted, status.Contains("others: ["));
        Assert.Equal(expectedHint, display.Transcript.LastHint);
    }

    [Fact]
    public void MicMuteDoesNotChangeTheOthersStateAndViceVersa()
    {
        var (orchestrator, display) = Create([], subscribesToOthers: true);

        orchestrator.HandleCommand(new InputCommand.ToggleMicMute());
        Assert.Contains("others: [", display.Transcript.LastStatus!);
        Assert.DoesNotContain("others: 🔇 muted", display.Transcript.LastStatus!);
        Assert.Contains("🔊 Others still listening", display.Transcript.LastHint!);

        orchestrator.HandleCommand(new InputCommand.ToggleMicMute()); // restore the mic
        orchestrator.HandleCommand(new InputCommand.ToggleOthersMute());
        Assert.Contains("me: [", display.Transcript.LastStatus!);
        Assert.DoesNotContain("me: 🔇 muted", display.Transcript.LastStatus!);
        Assert.Contains("🎤 Me still listening", display.Transcript.LastHint!);
    }

    [Fact]
    public void F3IsANoOpOutsideMeetingMode()
    {
        var (orchestrator, display) = Create([]);
        var statusBefore = display.Transcript.LastStatus;
        var hintBefore = display.Transcript.LastHint;

        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            Assert.True(orchestrator.HandleCommand(new InputCommand.ToggleOthersMute()));
        }
        finally
        {
            System.Console.SetOut(original);
        }

        Assert.Equal("", output.ToString());
        Assert.Equal(statusBefore, display.Transcript.LastStatus);
        Assert.Equal(hintBefore, display.Transcript.LastHint);
    }

    [Fact]
    public void SingleStreamStatusAndHintWordingIsByteIdentical()
    {
        var (orchestrator, display) = Create([]);

        orchestrator.HandleCommand(new InputCommand.ToggleMicMute());

        Assert.Equal("🔇 Microphone muted — press F2 to unmute", display.Transcript.LastHint);
        Assert.Equal(
            $"{Display.HistoryColor.Default.Ansi}   mic: 🔇 muted {Orchestrator.LevelMeter(0)}",
            display.Transcript.LastStatus);
    }

    [Fact]
    public void MutedHintNeverInvitesSpeech()
    {
        var (orchestrator, display) = Create([]);

        orchestrator.HandleCommand(new InputCommand.ToggleMicMute());

        Assert.Contains("muted", display.Transcript.LastHint);
        Assert.DoesNotContain("Start talking", display.Transcript.LastHint);
    }

    [Fact]
    public async Task LateMicActivityKeepsTheMutedHint()
    {
        var (orchestrator, display) = Create([]);
        orchestrator.HandleCommand(new InputCommand.ToggleMicMute());

        await Drive(orchestrator, new TranscriptionEvent.SpeechDetected(true));
        Assert.Contains("muted", display.Transcript.LastHint);

        await Drive(orchestrator, new TranscriptionEvent.Decoding(true));
        Assert.Contains("muted", display.Transcript.LastHint);
    }

    [Fact]
    public async Task LateOthersActivityStillNamesOthersWhileMuted()
    {
        var (orchestrator, display) = Create([], subscribesToOthers: true);
        orchestrator.HandleCommand(new InputCommand.ToggleMicMute());

        await Drive(orchestrator, new TranscriptionEvent.SpeechDetected(false));
        Assert.Equal("🔊 Others — listening; I'll transcribe when they pause",
            display.Transcript.LastHint);

        await Drive(orchestrator, new TranscriptionEvent.Decoding(false));
        Assert.Equal("⏳ Transcribing Others…", display.Transcript.LastHint);
    }

    [Fact]
    public void LoudMicSignalWhileMutedKeepsMeterAndWarnsForPhysicalClipping()
    {
        var monitorClock = new ManualClock();
        var mic = new AudioLevelMonitor(monitorClock.Read);
        var (orchestrator, display) = Create([], mic);

        // Ten seconds of rail samples make IsClipped true — but do not render
        // yet: RenderStatus latches _clipWarned, which would defeat the test.
        for (; monitorClock.Now <= 10_100; monitorClock.Now += 100)
            mic.Update(RailSignal());
        Assert.True(mic.IsClipped, "precondition: the mic must be clipping before muting");

        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);

            orchestrator.HandleCommand(new InputCommand.ToggleMicMute());
            Assert.Contains("full scale", output.ToString());
            Assert.Contains("🔇 muted", display.Transcript.LastStatus);
            Assert.Contains("mic: 🔇 muted [", display.Transcript.LastStatus);

            orchestrator.HandleCommand(new InputCommand.ToggleMicMute());
        }
        finally
        {
            System.Console.SetOut(original);
        }

        Assert.Contains("full scale", output.ToString());
    }
}
