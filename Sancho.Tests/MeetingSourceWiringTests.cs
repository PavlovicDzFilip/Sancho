using System.Threading.Channels;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The run's capture-source wiring, proved without a capture device: every run
/// gets a raw microphone source, and loopback is created only when subscribed.
/// Per-agent mutes are applied after capture. The factory double overrides only
/// the two public creation seams; the platform builders stay private.
/// </summary>
public class MeetingSourceWiringTests
{
    [Fact]
    public void MeetingModeCreatesPlainSourcesAndKeepsPerAgentMutesDownstream()
    {
        var factory = new RecordingAudioSourceFactory();
        var orchestrator = Create(factory, ["--meeting"], new DummyAgentService());

        var (mic, others) = orchestrator.CreateAudioSources();

        Assert.Same(factory.MicSource, mic);
        Assert.Same(factory.OthersSource, others);
        // Each intent reaches only its own stream, in either order.
        orchestrator.HandleCommand(new InputCommand.ToggleMicMute());
        Assert.True(orchestrator.MicMute.IsMuted);
        Assert.False(orchestrator.OthersMute.IsMuted);

        orchestrator.HandleCommand(new InputCommand.ToggleOthersMute());
        Assert.True(orchestrator.MicMute.IsMuted);
        Assert.True(orchestrator.OthersMute.IsMuted);

        orchestrator.HandleCommand(new InputCommand.ToggleMicMute());
        Assert.False(orchestrator.MicMute.IsMuted);
        Assert.True(orchestrator.OthersMute.IsMuted);

        orchestrator.HandleCommand(new InputCommand.ToggleOthersMute());
        Assert.False(orchestrator.MicMute.IsMuted);
        Assert.False(orchestrator.OthersMute.IsMuted);
    }

    [Fact]
    public void NonMeetingRunsCreateNoLoopback()
    {
        // A non-null agent makes the [] row a genuine default run; --notes is
        // the notes run. Both must build only the microphone source.
        foreach (var (args, agent) in new (string[], AgentService?)[]
                 {
                     ([], new DummyAgentService()),
                     (["--notes"], null),
                 })
        {
            var factory = new RecordingAudioSourceFactory();
            var orchestrator = Create(factory, args, agent);

            var (mic, others) = orchestrator.CreateAudioSources();

            Assert.Same(factory.MicSource, mic);
            Assert.Null(others);
            Assert.Equal(0, factory.LoopbackCalls);
        }
    }

    [Fact]
    public void MeetingNotesCreatesPlainLoopbackCapture()
    {
        var factory = new RecordingAudioSourceFactory();
        var orchestrator = Create(factory, ["--meeting", "--notes"], agent: null);

        var (mic, others) = orchestrator.CreateAudioSources();

        Assert.Same(factory.MicSource, mic);
        Assert.NotNull(others);
        Assert.Equal(1, factory.LoopbackCalls);
    }

    [Fact]
    public void LoopbackFailureDisposesTheMicSource()
    {
        var factory = new RecordingAudioSourceFactory(throwOnLoopback: true);
        var orchestrator = Create(factory, ["--meeting"], new DummyAgentService());

        Assert.Throws<InvalidOperationException>(() => orchestrator.CreateAudioSources());

        Assert.NotNull(factory.MicSource);
        Assert.True(factory.MicSource.Disposed);
    }

    private static Orchestrator Create(
        AudioSourceFactory factory, string[] args, AgentService? agent)
        => OrchestratorTestSeams.Create(
            audioSourceFactory: factory,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse(args),
            agentService: agent,
            // Keep mute toggle history writes off the shared console.
            display: new Display(new StringWriter(), () => (80, 24), OutputMode.Plain, () => false),
            micMonitor: new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance);

    /// <summary>Records the mute handed to each creation seam; never opens a device.</summary>
    private sealed class RecordingAudioSourceFactory(bool throwOnLoopback = false)
        : AudioSourceFactory(NullLoggerFactory.Instance, new DisplayAudioStatus(new Display()))
    {
        public RecordingSource? MicSource { get; private set; }
        public IAudioSource? OthersSource { get; private set; }
        public int LoopbackCalls { get; private set; }

        public override IAudioSource Create()
        {
            MicSource = new RecordingSource();
            return MicSource;
        }

        public override IAudioSource CreateLoopback()
        {
            if (throwOnLoopback)
                throw new InvalidOperationException("no loopback");

            LoopbackCalls++;
            OthersSource = new RecordingSource();
            return OthersSource;
        }
    }

    private sealed class RecordingSource : IAudioSource, IDisposable
    {
        public bool Disposed { get; private set; }

        public Task CaptureAsync(ChannelWriter<byte[]> writer, CancellationToken cancellationToken = default)
            => Task.CompletedTask;

        public void Dispose() => Disposed = true;
    }
}
