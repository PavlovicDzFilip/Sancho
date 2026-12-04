using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Sancho.Console.Orchestration;
using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Redirected runs: notes write one line per utterance and echo nothing, an
/// utterance prints once at capture, and a redirected-stdin run starts,
/// transcribes and quits without offering a control that cannot work.
/// </summary>
[Collection("Console capture")]
public class PlainContractTests
{
    [Fact]
    public async Task NotesMode_CompletedWritesOneLineAndDoesNotEcho()
    {
        var path = Path.Combine(Path.GetTempPath(), "sancho-notes-" + Guid.NewGuid() + ".md");
        var display = new Display();
        var orchestrator = new Orchestrator(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse(["--notes"]),
            agentService: null,
            display: display,
            micMonitor: new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance);

        var writer = new StreamWriter(path, append: false) { AutoFlush = true };
        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            typeof(Orchestrator)
                .GetField("_notes", BindingFlags.Instance | BindingFlags.NonPublic)!
                .SetValue(orchestrator, writer);

            System.Console.SetOut(output);
            using var lifetime = new CancellationTokenSource();
            await orchestrator.ConsumeTranscriptionEvents(
                Scripted(
                    [new TranscriptionEvent.Completed("hello"), new TranscriptionEvent.Completed("world")],
                    TestContext.Current.CancellationToken),
                lifetime, TestContext.Current.CancellationToken);
        }
        finally
        {
            System.Console.SetOut(original);
        }

        await writer.DisposeAsync();
        try
        {
            Assert.Equal(["hello", "world"], File.ReadAllLines(path));
            Assert.DoesNotContain("💬", output.ToString());
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task RedirectedStdinStartsTranscribesAndQuitsWithoutOfferingControls()
    {
        var display = new Display();
        var orchestrator = new Orchestrator(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse([]),
            agentService: new SilentAgent(),
            display: display,
            micMonitor: new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance);

        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            display.Start(WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: false));

            using var lifetime = new CancellationTokenSource();
            await orchestrator.ConsumeTranscriptionEvents(
                Scripted([new TranscriptionEvent.Completed("hello")],
                    TestContext.Current.CancellationToken),
                lifetime, TestContext.Current.CancellationToken);

            using var keys = new CancellationTokenSource();
            var keyboard = new KeyboardInput(available: false);
            var run = keyboard.RunAsync(_ => true, keys.Token);
            Assert.False(run.IsCompleted);
            await keys.CancelAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        finally
        {
            System.Console.SetOut(original);
        }

        var text = output.ToString();
        Assert.Contains("💬 hello", text);
        Assert.Contains("No interactive controls", text);
        Assert.DoesNotContain("F2", text);
        Assert.DoesNotContain("Ctrl+C", text);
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

    private sealed class SilentAgent : AgentService
    {
        public override bool ContinueSession => false;
        public override bool Interrupt() => false;
        public override void Send(string sentence) { }
        public override void VerifyAvailable() { }
        public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) => [];
        public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages() => [];

        public override IAsyncEnumerable<AgentEvent> RunAsync(CancellationToken ct = default)
            => Empty();

        private static async IAsyncEnumerable<AgentEvent> Empty()
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
