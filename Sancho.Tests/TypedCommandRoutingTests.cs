using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Sancho.Console;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Input;
using Sancho.Console.LocalCommands;
using Sancho.Console.Orchestration;
using Sancho.Console.Transcription;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The orchestrator's typed routing end to end: ordinary text keeps the
/// utterance funnel, <c>!</c> runs on the serial local lane without the agent,
/// <c>/</c> reaches the agent as its own message, and prefix errors execute and
/// send nothing. The runner is faked; no host shell is involved.
/// </summary>
public class TypedCommandRoutingTests
{
    [Fact]
    public async Task BangRunsThroughTheRunnerAndNeverReachesTheAgent()
    {
        var runner = new FakeLocalCommandRunner { Lines = ["hi"] };
        await using var session = new Session(runner: runner);
        session.StartConsumer();

        await CommitBangAndAwaitPresentation(session, runner, "!echo hi");

        Assert.Equal(["echo hi", "__sentinel__"], runner.Commands);
        Assert.Contains("!echo hi", session.ChatText);
        Assert.Contains("hi", session.ChatText);
        Assert.Empty(session.Agent.Sent);
    }

    [Fact]
    public void SlashReachesTheAgentAsOneExactUnlabelledMessage()
    {
        var session = new Session();
        session.Orchestrator.InputQueue.MarkReady();

        session.Type("/review");
        Assert.True(session.Commit());

        Assert.Equal(["/review"], session.Agent.Sent);
    }

    [Fact]
    public void SpeechQueuedBeforeSlashYieldsToTheSlashThenSendsOnTheNextReady()
    {
        var session = new Session();
        Assert.True(session.Orchestrator.SubmitUtterance("spoken", fromMic: true));

        session.Type("/review");
        session.Orchestrator.InputQueue.MarkReady();
        Assert.True(session.Commit());

        Assert.Equal(["/review"], session.Agent.Sent);

        session.Orchestrator.InputQueue.MarkReady();
        session.Orchestrator.TryFlushBuffer();

        Assert.Equal(["/review", "spoken"], session.Agent.Sent);
    }

    [Fact]
    public void TwoSlashMessagesAreTwoSeparateSends()
    {
        var session = new Session();

        session.Orchestrator.InputQueue.MarkReady();
        session.Type("/one");
        Assert.True(session.Commit());

        session.Orchestrator.InputQueue.MarkReady();
        session.Type("/two");
        Assert.True(session.Commit());

        Assert.Equal(["/one", "/two"], session.Agent.Sent);
    }

    [Fact]
    public async Task EmptyPrefixesShowDimErrorsAndExecuteOrSendNothing()
    {
        var runner = new FakeLocalCommandRunner();
        await using var session = new Session(runner: runner);
        session.StartConsumer();

        session.Type("!");
        Assert.True(session.Commit());
        AssertPrefixError(session, "⚠ Nothing to run after !");
        Assert.Equal("", session.Display.InputRow.Draft);

        session.Type("!a\nb");
        Assert.True(session.Commit());
        AssertPrefixError(session, "⚠ Local commands must be one line");

        session.Type("/   ");
        Assert.True(session.Commit());
        AssertPrefixError(session, "⚠ Nothing to send after /");

        Assert.Empty(runner.Commands);
        Assert.Empty(session.Agent.Sent);
    }

    [Fact]
    public async Task NotesModeRunsLocalOutputButWritesNoNotesAndErrorsOnSlash()
    {
        var runner = new FakeLocalCommandRunner { Lines = ["hi"] };
        await using var session = new Session(args: ["--notes"], runner: runner, withAgent: false);
        using var notesBuffer = new MemoryStream();
        using var notes = new StreamWriter(notesBuffer, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
        OrchestratorTestSeams.SetNotes(session.Orchestrator, notes);
        session.StartConsumer();

        string NotesText() => new System.Text.UTF8Encoding(false).GetString(notesBuffer.ToArray());

        await CommitBangAndAwaitPresentation(session, runner, "!echo hi");
        Assert.Equal("", NotesText());

        session.Type("/review");
        Assert.True(session.Commit());
        AssertPrefixError(session, "⚠ No agent in --notes mode — /commands need an agent");
        Assert.Equal("", NotesText());
        Assert.Empty(session.Agent.Sent);
    }

    [Fact]
    public void MeetingSlashIsForwardedWithoutTheMeLabelWhileOrdinaryTextKeepsIt()
    {
        var session = new Session(args: ["--meeting"]);
        session.Orchestrator.InputQueue.MarkReady();

        session.Type("hi");
        Assert.True(session.Commit());
        Assert.Contains("💬 Me: hi", session.ChatText);

        session.Type("/review");
        Assert.True(session.Commit());
        session.Orchestrator.InputQueue.MarkReady();
        session.Orchestrator.TryFlushBuffer();

        Assert.Contains("💬 /review", session.ChatText);
        Assert.DoesNotContain(session.ChatText, line => line.Contains("Me: /review", StringComparison.Ordinal));
        Assert.Equal(["Me: hi", "/review"], session.Agent.Sent);
    }

    [Fact]
    public async Task SpokenLinesBeginningWithAPrefixStayOrdinary()
    {
        var runner = new FakeLocalCommandRunner();
        await using var session = new Session(args: ["--meeting"], runner: runner);
        session.StartConsumer();
        session.Orchestrator.InputQueue.MarkReady();
        using var capture = new CancellationTokenSource();

        await session.Orchestrator.ConsumeTranscriptionEvents(
            Scripted(
                [
                    new TranscriptionEvent.Completed("!echo hi", FromMic: true),
                    new TranscriptionEvent.Completed("/review", FromMic: false),
                ],
                TestContext.Current.CancellationToken),
            capture,
            TestContext.Current.CancellationToken);

        session.Orchestrator.InputQueue.MarkReady();
        session.Orchestrator.TryFlushBuffer();

        Assert.Equal(["Me: !echo hi", "Others: /review"], session.Agent.Sent);
        Assert.Empty(runner.Commands);
    }

    [Fact]
    public async Task LocalOutputRendersWhileAnInterruptedTurnIsSuppressed()
    {
        var agent = new RecordingAgent { InterruptResult = true };
        var runner = new FakeLocalCommandRunner { Lines = ["visible"] };
        await using var session = new Session(agent: agent, runner: runner);
        session.StartConsumer();

        // The interrupt sets the suppression flag that hides the abandoned turn.
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        await CommitBangAndAwaitPresentation(session, runner, "!echo visible");

        Assert.Contains("!echo visible", session.ChatText);
        Assert.Contains("visible", session.ChatText);
        Assert.Empty(agent.Sent);
    }

    [Fact]
    public async Task PlainLocalOutputHasNoEscapeBytesAndShowsTheExitLine()
    {
        using var writer = new StringWriter();
        var runner = new FakeLocalCommandRunner
        {
            Lines = ["\e[31mred\e[0m"],
            Result = new LocalCommandResult.Completed(3),
        };
        await using var session = new Session(runner: runner, output: writer);
        session.StartConsumer();

        await CommitBangAndAwaitPresentation(session, runner, "!fail");

        var text = writer.ToString();
        Assert.DoesNotContain('\e', text);
        Assert.Contains("!fail", text);
        Assert.Contains("red", text);
        Assert.Contains("↳ exit 3", text);
    }

    [Fact]
    public void PlainSlashPrintsAsATypedMessage()
    {
        using var writer = new StringWriter();
        var session = new Session(output: writer);
        session.Orchestrator.InputQueue.MarkReady();

        session.Type("/review");
        Assert.True(session.Commit());

        var text = writer.ToString();
        Assert.Contains("💬 /review", text);
        Assert.DoesNotContain("Me: /review", text);
        Assert.False(text.Contains('\e'), text);
    }

    [Fact]
    public async Task ASecondBangWaitsForTheFirstAndCommitDoesNotBlock()
    {
        var runner = new GateRunner();
        await using var session = new Session(runner: runner);
        session.StartConsumer();

        session.Type("!one");
        Assert.True(session.Commit());
        await runner.FirstStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // The commit returns while the first runner is still blocked; the second
        // waits on the serial lane.
        session.Type("!two");
        Assert.True(session.Commit());
        Assert.Single(runner.Commands);

        runner.Release.TrySetResult();
        await runner.SecondStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(["one", "two"], runner.Commands);
        Assert.Contains("second", session.ChatText);
    }

    [Fact]
    public async Task CancellingTheConsumerCancelsTheInFlightRunner()
    {
        var runner = new BlockingLocalCommandRunner();
        await using var session = new Session(runner: runner);
        session.StartConsumer();

        session.Type("!sleep");
        Assert.True(session.Commit());
        await runner.Started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        await session.Lifetime.CancelAsync();
        await session.Consumer;

        Assert.True(runner.ObservedCancellation);
        Assert.DoesNotContain(session.ChatText, line => line.StartsWith("↳ exit", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ABangCommitAfterTheLaneGivesUpKeepsTheDraft()
    {
        var missing = Path.Combine(Path.GetTempPath(), "sancho-missing-" + Guid.NewGuid());
        var runner = new FakeLocalCommandRunner();
        await using var session = new Session(runner: runner, directoryPath: missing);
        session.StartConsumer();

        // An unresolvable run directory closes the lane; it must not stay open
        // and silently accept commands it can never run.
        await session.Consumer;

        session.Type("!echo hi");
        Assert.True(session.Commit());

        Assert.Equal("!echo hi", session.Display.InputRow.Draft);
        Assert.False(session.Display.InputRow.Available);
        Assert.Empty(runner.Commands);
        Assert.Contains(session.Logger.Entries, entry => entry.Level == LogLevel.Error);
    }

    // ── Helpers ────────────────────────────────────────────────────

    private static void AssertPrefixError(Session session, string expected)
    {
        var line = session.Display.History.Snapshot()[^1];
        Assert.Equal(expected, line.Text);
        Assert.Equal(Display.HistoryColor.Dim.Ansi, line.Ansi);
    }

    /// <summary>
    /// Commits one <c>!</c> command, then a sentinel. The serial lane starts the
    /// sentinel only after the first command's presentation has fully returned,
    /// so awaiting the sentinel is a deterministic handshake with no polling.
    /// </summary>
    private static async Task CommitBangAndAwaitPresentation(
        Session session, FakeLocalCommandRunner runner, string command)
    {
        session.Type(command);
        Assert.True(session.Commit());
        session.Type("!__sentinel__");
        Assert.True(session.Commit());
        await runner.SecondCallStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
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

    private sealed class Session : IAsyncDisposable
    {
        public Display Display { get; }
        public RecordingAgent Agent { get; }
        public ILocalCommandRunner Runner { get; }
        public Orchestrator Orchestrator { get; }
        public ListLogger<Orchestrator> Logger { get; } = new();
        public CancellationTokenSource Lifetime { get; } = new();
        public Task Consumer { get; private set; } = Task.CompletedTask;

        public Session(
            string[]? args = null,
            ILocalCommandRunner? runner = null,
            bool withAgent = true,
            RecordingAgent? agent = null,
            TextWriter? output = null,
            string? directoryPath = null)
        {
            var cliArgs = CliArgs.Parse(args ?? []);
            if (directoryPath is not null)
                cliArgs = cliArgs with { DirectoryPath = directoryPath };
            Display = new Display(
                output ?? new StringWriter(),
                () => (80, 24),
                OutputMode.Plain,
                () => false);
            Agent = agent ?? new RecordingAgent();
            Runner = runner ?? NoLocalCommands.Instance;
            Orchestrator = OrchestratorTestSeams.Create(
                audioSourceFactory: null!,
                transcriptionService: null!,
                cliArgs: cliArgs,
                agentService: withAgent ? Agent : null,
                display: Display,
                micMonitor: new AudioLevelMonitor(),
                commandRunner: Runner,
                logger: Logger);
            Display.Start(WorkspaceHelp.Compose(cliArgs, keyboardAvailable: true));
        }

        public string[] ChatText => Display.History.Snapshot().Select(line => line.Text).ToArray();

        public void StartConsumer() => Consumer = Orchestrator.ConsumeLocalCommandsAsync(Lifetime.Token);

        public void Type(string text)
        {
            foreach (var character in text)
                Assert.True(Orchestrator.HandleCommand(new InputCommand.InsertCharacter(character)));
        }

        public bool Commit() => Orchestrator.HandleCommand(new InputCommand.CommitDraft());

        public async ValueTask DisposeAsync()
        {
            await Lifetime.CancelAsync();
            await Consumer;
            Lifetime.Dispose();
            Display.Dispose();
        }
    }

    private sealed class GateRunner : ILocalCommandRunner
    {
        private readonly List<string> _commands = [];

        public TaskCompletionSource FirstStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource SecondStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Release { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IReadOnlyList<string> Commands
        {
            get
            {
                lock (_commands)
                    return _commands.ToArray();
            }
        }

        public async Task<LocalCommandResult> RunAsync(
            string command,
            string workingDirectory,
            Action<string> onOutputLine,
            CancellationToken ct)
        {
            int position;
            lock (_commands)
            {
                _commands.Add(command);
                position = _commands.Count;
            }

            if (position == 1)
            {
                onOutputLine("first");
                FirstStarted.TrySetResult();
                await Release.Task;
            }
            else
            {
                onOutputLine("second");
                SecondStarted.TrySetResult();
            }

            return new LocalCommandResult.Completed(0);
        }
    }

}
