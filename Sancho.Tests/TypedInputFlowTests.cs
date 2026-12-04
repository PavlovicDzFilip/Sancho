using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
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
/// Typed input as the user experiences it: a commit travels the same funnel as
/// one completed spoken utterance, so chat, queue batching, meeting labels,
/// notes and plain output cannot diverge. Delivery never loses text that was
/// not accepted, and a failed delivery cannot fault the key loop.
/// </summary>
public class TypedInputFlowTests
{
    [Fact]
    public void TypedCommitFlushesExactlyLikeSpeech()
    {
        var session = new Session();
        session.Orchestrator.InputQueue.MarkReady();

        session.Type("hello");
        Assert.True(session.Commit());

        Assert.Equal(new[] { "hello" }, session.Agent.Sent);
        Assert.Equal("", session.Display.InputRow.Draft);
        Assert.Equal(1, session.Chat.Count(line => line.Text == "💬 hello"));
    }

    [Fact]
    public void EmptyAndWhitespaceCommitSendNothingAndClear()
    {
        var session = new Session();
        session.Orchestrator.InputQueue.MarkReady();

        Assert.True(session.Commit());

        session.Type("   ");
        Assert.True(session.Commit());

        Assert.Empty(session.Agent.Sent);
        Assert.Equal("", session.Display.InputRow.Draft);
        Assert.DoesNotContain(session.Chat, line => line.Text.StartsWith("💬"));
    }

    [Fact]
    public void PunctuationOnlyCommitIsDelivered()
    {
        var session = new Session();
        session.Orchestrator.InputQueue.MarkReady();

        session.Type("?!");
        Assert.True(session.Commit());

        Assert.Equal(new[] { "?!" }, session.Agent.Sent);
    }

    [Fact]
    public void BackspaceAndEscapeOnlyEditTheDraft()
    {
        var session = new Session();
        session.Type("abc");

        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.RemoveLastCharacter()));
        session.Type("d");
        Assert.Equal("abd", session.Display.InputRow.Draft);

        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.ClearDraft()));
        Assert.Equal("", session.Display.InputRow.Draft);

        // Escape on an empty draft is a no-op.
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.ClearDraft()));
        Assert.Equal("", session.Display.InputRow.Draft);

        Assert.Empty(session.Agent.Sent);
    }

    [Fact]
    public void BusyAssistantShowsTwoCommitsAsPendingAndBatchesInArrivalOrder()
    {
        var session = new Session();

        session.Type("hello");
        Assert.True(session.Commit());
        // The commit-path UpdateTranscript is what paints the pending row while
        // the assistant is busy and no Ready event will refresh the queue.
        Assert.Contains(session.Display.LastFrame, row => row.Contains("⏳ hello"));

        session.Type("second");
        Assert.True(session.Commit());
        Assert.Contains(session.Display.LastFrame, row => row.Contains("⏳ second"));

        Assert.Empty(session.Agent.Sent);

        session.Orchestrator.InputQueue.MarkReady();
        session.Orchestrator.TryFlushBuffer();

        Assert.Equal(
            new[] { "hello" + Environment.NewLine + "second" }, session.Agent.Sent);
        Assert.Empty(session.Orchestrator.InputQueue.Snapshot());
        Assert.Equal(2, session.Chat.Count(line => line.Text.StartsWith("💬")));
    }

    [Fact]
    public void MixedPendingSpeechAndTypedCommitJoinInArrivalOrder()
    {
        var session = new Session();

        Assert.True(session.Orchestrator.SubmitUtterance("spoken", fromMic: true));
        session.Type("hello");
        Assert.True(session.Commit());

        session.Orchestrator.InputQueue.MarkReady();
        session.Orchestrator.TryFlushBuffer();

        Assert.Equal(
            new[] { "spoken" + Environment.NewLine + "hello" }, session.Agent.Sent);
        var chat = session.Chat
            .Select(line => line.Text)
            .Where(text => text.StartsWith("💬"))
            .ToArray();
        Assert.Equal(new[] { "💬 spoken", "💬 hello" }, chat);
    }

    [Fact]
    public async Task MeetingModeTypedCommitIsLabelledMe()
    {
        var session = new Session(args: new[] { "--meeting" });

        session.Type("hi");
        Assert.True(session.Commit());
        AssertRowUsesColour(
            session.Display.LastFrame.Single(row => row.Contains("⏳ Me: hi")),
            "⏳ Me: hi", "36");

        // The system-output stream is untouched: it keeps its own label/colour.
        using var capture = new CancellationTokenSource();
        await session.Orchestrator.ConsumeTranscriptionEvents(
            Scripted(
                new[] { new TranscriptionEvent.Completed("others", FromMic: false) },
                TestContext.Current.CancellationToken),
            capture, TestContext.Current.CancellationToken);
        AssertRowUsesColour(
            session.Display.LastFrame.Single(row => row.Contains("⏳ Others: others")),
            "⏳ Others: others", "35");

        session.Orchestrator.InputQueue.MarkReady();
        session.Orchestrator.TryFlushBuffer();

        Assert.Equal(
            new[] { "Me: hi" + Environment.NewLine + "Others: others" }, session.Agent.Sent);
        Assert.Contains(session.Chat, line => line.Text == "💬 Me: hi");
        Assert.Contains(session.Chat, line => line.Text == "💬 Others: others");
    }

    [Fact]
    public void NotesModeTypedCommitWritesOneLineAndNoChatLine()
    {
        var path = Path.Combine(Path.GetTempPath(), "sancho-notes-" + Guid.NewGuid() + ".md");
        var session = new Session(args: new[] { "--notes" }, withAgent: false);
        using var notes = new StreamWriter(path, append: false) { AutoFlush = true };
        OrchestratorTestSeams.SetNotes(session.Orchestrator, notes);

        try
        {
            session.Type("hello");
            Assert.True(session.Commit());

            Assert.Equal("", session.Display.InputRow.Draft);
            Assert.DoesNotContain(session.Chat, line => line.Text.StartsWith("💬"));
        }
        finally
        {
            notes.Dispose();
            Assert.Equal(new[] { "hello" }, File.ReadAllLines(path));
            File.Delete(path);
        }
    }

    [Fact]
    public void NotesWriteFailureWarnsAndKeepsTheDraft()
    {
        var session = new Session(args: new[] { "--notes" }, withAgent: false);
        using var notes = new ThrowingNotesWriter();
        OrchestratorTestSeams.SetNotes(session.Orchestrator, notes);

        session.Type("hello");
        Assert.True(session.Commit());

        Assert.Equal("hello", session.Display.InputRow.Draft);
        Assert.Contains(session.Chat, line => line.Text.Contains("Could not write notes"));
        Assert.Contains(session.Logger.Entries, entry =>
            entry.Level == LogLevel.Error && entry.Message.Contains("Could not write notes"));
    }

    [Fact]
    public void UnavailableInputRefusesCommit()
    {
        var session = new Session();
        session.Display.InputRow.SetAvailable(false);

        session.Type("hello");
        Assert.True(session.Commit());

        Assert.Equal("hello", session.Display.InputRow.Draft);
        Assert.Empty(session.Orchestrator.InputQueue.Snapshot());
        Assert.Empty(session.Agent.Sent);

        // The queue was never stopped: once the row is available again the
        // retained draft delivers normally.
        session.Display.InputRow.SetAvailable(true);
        Assert.True(session.Commit());
        session.Orchestrator.InputQueue.MarkReady();
        session.Orchestrator.TryFlushBuffer();

        Assert.Equal(new[] { "hello" }, session.Agent.Sent);
    }

    [Fact]
    public void StoppedAssistantKeepsTheDraftAndSendsNothing()
    {
        var session = new Session();
        session.Orchestrator.InputQueue.Stop();

        session.Type("hello");
        Assert.True(session.Commit());

        Assert.Equal("hello", session.Display.InputRow.Draft);
        Assert.False(session.Display.InputRow.Available);
        Assert.Empty(session.Agent.Sent);
        Assert.Empty(session.Orchestrator.InputQueue.Snapshot());

        // AC17's "no later commit sends anything" is pinned here too, not only
        // at the live-but-unavailable seam.
        Assert.True(session.Commit());
        Assert.Equal("hello", session.Display.InputRow.Draft);
        Assert.Empty(session.Agent.Sent);
        Assert.Empty(session.Orchestrator.InputQueue.Snapshot());
    }

    [Fact]
    public void TypedInputWorksWhileMuted()
    {
        var session = new Session();
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.ToggleMicMute()));
        session.Orchestrator.InputQueue.MarkReady();

        session.Type("hello");
        Assert.True(session.Commit());

        Assert.Equal(new[] { "hello" }, session.Agent.Sent);
        Assert.Contains(session.Chat, line => line.Text == "🔇 Microphone muted");
    }

    [Fact]
    public async Task TypedInputStillReachesTheAgentAfterTranscriptionFails()
    {
        var session = new Session();
        using var capture = new CancellationTokenSource();
        await session.Orchestrator.ConsumeTranscriptionEvents(
            Scripted(
                new[] { new TranscriptionEvent.Failed("mic lost") },
                TestContext.Current.CancellationToken),
            capture, TestContext.Current.CancellationToken);

        session.Orchestrator.InputQueue.MarkReady();
        session.Type("hello");
        Assert.True(session.Commit());

        Assert.Equal(new[] { "hello" }, session.Agent.Sent);
    }

    [Fact]
    public void PlainTypedCommitPrintsOneSpeechLine()
    {
        using var writer = new StringWriter();
        var session = new Session(interactive: false, output: writer);
        session.Orchestrator.InputQueue.MarkReady();

        session.Type("hello");
        Assert.True(session.Commit());

        var text = writer.ToString();
        Assert.Equal(1, Count(text, "💬 hello"));
        Assert.False(text.Contains('\e'), text);
        Assert.DoesNotContain("❯", text);
        Assert.DoesNotContain("▌", text);
    }

    [Fact]
    public void ThrowingDeliveryKeepsTheDraftAndLogsError()
    {
        var agent = new RecordingAgent { ThrowOnSend = true };
        var session = new Session(agent: agent);
        session.Orchestrator.InputQueue.MarkReady();

        session.Type("hello");
        Assert.True(session.Commit());

        Assert.Equal("hello", session.Display.InputRow.Draft);
        Assert.Empty(agent.Sent);
        Assert.Equal(1, session.Logger.Entries.Count(entry => entry.Level == LogLevel.Error));
        Assert.Contains(session.Logger.Entries, entry => entry.Message.Contains("Typed commit failed"));

        // The throw came from the send after Add accepted, so the line stays
        // queued while the draft is kept: a retry would send it twice. Recorded
        // in ADR-0011; the settled rule is still "keep the text".
        Assert.Equal(
            new[] { "hello" },
            session.Orchestrator.InputQueue.Snapshot().Select(line => line.Text));
    }

    [Fact]
    public void CtrlCInterruptKeepsTheDraft()
    {
        var clock = 0L;
        var session = new Session();
        session.Orchestrator.Clock = () => clock;
        session.Type("hello");

        clock = 100;
        Assert.True(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));
        Assert.Equal("hello", session.Display.InputRow.Draft);

        clock = 500; // inside the quit window armed by the idle press
        Assert.False(session.Orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));
        Assert.Equal("hello", session.Display.InputRow.Draft);
        Assert.Empty(session.Agent.Sent);
    }

    // ── Helpers ────────────────────────────────────────────────────

    /// <summary>
    /// Asserts the rendered row paints <paramref name="text"/> with the colour
    /// behind SGR <paramref name="sgr"/>. The frame is Spectre's eight-bit
    /// rewrite of that colour, so compare parsed styles, not raw escape bytes.
    /// </summary>
    private static void AssertRowUsesColour(string row, string text, string sgr)
    {
        var expected = StyledText.Parse($"\e[{sgr}mX")[0].Style.Foreground;
        var run = StyledText.Parse(row).Single(run => run.Text.Contains(text));
        Assert.Equal(expected, run.Style.Foreground);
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

    /// <summary>
    /// One headless session: an interactive workspace (or plain writer), the
    /// orchestrator under test, and a recording backend. The input panel starts
    /// available, as it does for every headless display.
    /// </summary>
    private sealed class Session
    {
        public Display Display { get; }
        public RecordingAgent Agent { get; }
        public ListLogger<Orchestrator> Logger { get; } = new();
        public Orchestrator Orchestrator { get; }

        public Session(
            string[]? args = null,
            bool interactive = true,
            bool withAgent = true,
            RecordingAgent? agent = null,
            TextWriter? output = null)
        {
            var cliArgs = CliArgs.Parse(args ?? []);
            Display = new Display(
                output ?? new StringWriter(),
                () => (80, 24),
                interactive ? OutputMode.Interactive : OutputMode.Plain,
                () => true);
            Agent = agent ?? new RecordingAgent();
            Orchestrator = new Orchestrator(
                audioSourceFactory: null!,
                transcriptionService: null!,
                cliArgs: cliArgs,
                agentService: withAgent ? Agent : null,
                display: Display,
                micMonitor: new AudioLevelMonitor(),
                logger: Logger);
            Display.Start(WorkspaceHelp.Compose(cliArgs, keyboardAvailable: true));
        }

        public IReadOnlyList<StyledLine> Chat => Display.History.Snapshot();

        public void Type(string text)
        {
            foreach (var character in text)
                Assert.True(Orchestrator.HandleCommand(new InputCommand.InsertCharacter(character)));
        }

        public bool Commit() => Orchestrator.HandleCommand(new InputCommand.CommitDraft());
    }

    private sealed class RecordingAgent : AgentService
    {
        public List<string> Sent { get; } = [];
        public bool ThrowOnSend { get; set; }

        public override bool ContinueSession => false;
        public override bool Interrupt() => false;
        public override void VerifyAvailable() { }
        public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) => [];
        public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages() => [];

        public override void Send(string sentence)
        {
            if (ThrowOnSend)
                throw new IOException("send failed");
            Sent.Add(sentence);
        }

        public override IAsyncEnumerable<AgentEvent> RunAsync(CancellationToken ct = default)
            => Empty();

        private static async IAsyncEnumerable<AgentEvent> Empty()
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private sealed class ThrowingNotesWriter() : StreamWriter(new MemoryStream())
    {
        public override void WriteLine(string? value) => throw new IOException("disk full");
    }
}
