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
/// Microphone startup wiring, proved without a capture device. Loopback is
/// created on demand by the per-workspace capture session.
/// </summary>
public class MeetingSourceWiringTests
{
    [Fact]
    public void MeetingWorkspaceKeepsPerAgentMutesDownstream()
    {
        var factory = new RecordingAudioSourceFactory();
        var orchestrator = Create(factory, [], new DummyAgentService(), subscribesToOthers: true);

        var mic = orchestrator.CreateAudioSource();

        Assert.Same(factory.MicSource, mic);
        Assert.Equal(0, factory.LoopbackCalls);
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

            var mic = orchestrator.CreateAudioSource();

            Assert.Same(factory.MicSource, mic);
            Assert.Equal(0, factory.LoopbackCalls);
        }
    }

    private static Orchestrator Create(
        AudioSourceFactory factory,
        string[] args,
        AgentService? agent,
        bool subscribesToOthers = false)
        => OrchestratorTestSeams.Create(
            audioSourceFactory: factory,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse(args),
            agentService: agent,
            // Keep mute toggle history writes off the shared console.
            display: new Display(new StringWriter(), () => (80, 24), OutputMode.Plain, () => false),
            micMonitor: new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance,
            subscribesToOthers: subscribesToOthers);

    /// <summary>Records the mute handed to each creation seam; never opens a device.</summary>
    private sealed class RecordingAudioSourceFactory()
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
