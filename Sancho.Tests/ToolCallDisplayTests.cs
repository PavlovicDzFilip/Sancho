using System.Runtime.CompilerServices;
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
/// Tool-call collapse as the user sees it: one dim line per maximal run,
/// emitted once at close before the closing event's output, with the count and
/// failure tail, one display row, and the same text in plain output.
/// </summary>
[Collection("Console capture")]
public class ToolCallDisplayTests
{
    private const string Prefix = "🔧 Tool Call";

    [Fact]
    public async Task OneCallThenAssistantTextRendersOneToolLineBeforeTheText()
    {
        using var workspace = new Workspace();
        var orchestrator = Create(workspace.Display);

        await Drive(orchestrator,
            new AgentEvent.ToolUse("Bash", "rm -rf"),
            new AgentEvent.AssistantText("done"));

        var history = History(workspace.Display);
        Assert.Equal($"{Prefix} Bash: rm -rf", history[0]);
        Assert.Equal("done", history[1]);
        Assert.Single(ToolLines(workspace.Display));
    }

    [Theory]
    [InlineData(2, " (+1)")]
    [InlineData(4, " (+3)")]
    public async Task NCallsRenderOneLineWithNMinusOne(int count, string suffix)
    {
        using var workspace = new Workspace();
        var orchestrator = Create(workspace.Display);

        var events = Enumerable.Range(0, count)
            .Select(i => (AgentEvent)new AgentEvent.ToolUse(i == 0 ? "Bash" : "Read", $"call-{i}"))
            .Append(new AgentEvent.AssistantText("done"))
            .ToArray();

        await Drive(orchestrator, events);

        var tool = Assert.Single(ToolLines(workspace.Display));
        Assert.Equal($"{Prefix} Bash: call-0{suffix}", tool);
    }

    public static IEnumerable<object[]> Boundaries()
    {
        yield return [new AgentEvent.AssistantText("text")];
        yield return [new AgentEvent.Status("status", AgentStatusKind.Info)];
        yield return [new AgentEvent.Status("[claude-code:unrecognized_model] x", AgentStatusKind.Info)];
        yield return [new AgentEvent.Error("boom")];
        yield return [AgentEvent.TurnStart.Instance];
        yield return [AgentEvent.TurnComplete.Instance];
        yield return [AgentEvent.TurnInterrupted.Instance];
        yield return [AgentEvent.Ready.Instance];
    }

    [Theory]
    [MemberData(nameof(Boundaries))]
    public async Task EachBoundaryClosesTheRunAndTheNextCallStartsANewLine(AgentEvent boundary)
    {
        using var workspace = new Workspace();
        var orchestrator = Create(workspace.Display);

        await Drive(orchestrator,
            new AgentEvent.ToolUse("Bash", "first"),
            boundary,
            new AgentEvent.ToolUse("Read", "second"),
            new AgentEvent.ToolUse("Read", "third"));

        var tools = ToolLines(workspace.Display);
        Assert.Equal(2, tools.Length);
        Assert.Equal($"{Prefix} Bash: first", tools[0]);
        Assert.Equal($"{Prefix} Read: second (+1)", tools[1]);
    }

    [Fact]
    public async Task PerCallResultLinesAreGoneInEveryMode()
    {
        using var workspace = new Workspace();
        var orchestrator = Create(workspace.Display);

        await Drive(orchestrator,
            new AgentEvent.ToolUse("Bash", "ls"),
            new AgentEvent.ToolResult("tool-1", false),
            new AgentEvent.ToolUse("Bash", "pwd"),
            new AgentEvent.ToolResult("tool-2", true),
            new AgentEvent.AssistantText("done"));

        var history = History(workspace.Display);
        Assert.DoesNotContain(history, line => line.Contains("tool-1") || line.Contains("tool-2"));
        Assert.DoesNotContain(history, line => line.Contains('✓'));
        Assert.DoesNotContain(history, line => line.Contains('✗') && !line.StartsWith(Prefix, StringComparison.Ordinal));
    }

    [Fact]
    public async Task FailedRunAppendsExactlyOneMarker()
    {
        using var workspace = new Workspace();
        var orchestrator = Create(workspace.Display);

        await Drive(orchestrator,
            new AgentEvent.ToolUse("Bash", "false"),
            new AgentEvent.ToolResult("tool-1", false),
            new AgentEvent.ToolUse("Bash", "also-false"),
            new AgentEvent.ToolResult("tool-2", true),
            new AgentEvent.AssistantText("done"));

        var tool = Assert.Single(ToolLines(workspace.Display));
        Assert.EndsWith(" ✗", tool);
        Assert.Equal(1, Count(tool, "✗"));
        Assert.Contains("(+1)", tool);
    }

    [Fact]
    public async Task CleanRunHasNoFailureMarker()
    {
        using var workspace = new Workspace();
        var orchestrator = Create(workspace.Display);

        await Drive(orchestrator,
            new AgentEvent.ToolUse("Bash", "true"),
            new AgentEvent.ToolResult("tool-1", false),
            new AgentEvent.AssistantText("done"));

        var tool = Assert.Single(ToolLines(workspace.Display));
        Assert.DoesNotContain("✗", tool);
    }

    [Fact]
    public async Task WhitespaceOnlyPreviewRendersJustTheName()
    {
        using var workspace = new Workspace();
        var orchestrator = Create(workspace.Display);

        await Drive(orchestrator,
            new AgentEvent.ToolUse("Bash", "  \n\t "),
            new AgentEvent.AssistantText("done"));

        Assert.Equal($"{Prefix} Bash", Assert.Single(ToolLines(workspace.Display)));
    }

    [Fact]
    public async Task EmbeddedNewlinesAndTabsRenderOneLogicalAndOneDisplayRow()
    {
        using var workspace = new Workspace();
        var orchestrator = Create(workspace.Display);

        await Drive(orchestrator,
            new AgentEvent.ToolUse("Bash", "first\n\tsecond"),
            new AgentEvent.AssistantText("done"));

        var tool = Assert.Single(ToolLines(workspace.Display));
        Assert.Equal($"{Prefix} Bash: first second", tool);
        Assert.DoesNotContain('\n', tool);
        Assert.Equal(1, workspace.Display.LastFrame.Count(row => row.Contains("Tool Call")));
    }

    [Fact]
    public async Task EmptyNameRendersLabelOnlyWithTheTail()
    {
        using var workspace = new Workspace();
        var orchestrator = Create(workspace.Display);

        await Drive(orchestrator,
            new AgentEvent.ToolUse("", "ignored"),
            new AgentEvent.ToolUse("", "ignored"),
            new AgentEvent.AssistantText("done"));

        Assert.Equal($"{Prefix} (+1)", Assert.Single(ToolLines(workspace.Display)));
    }

    [Fact]
    public async Task ErrorOrdersTheRunLineFirstAndStillRendersTheMessage()
    {
        using var workspace = new Workspace();
        var orchestrator = Create(workspace.Display);

        await Drive(orchestrator,
            new AgentEvent.ToolUse("Bash", "ls"),
            new AgentEvent.Error("boom"));

        var history = History(workspace.Display);
        Assert.Equal($"{Prefix} Bash: ls", history[0]);
        Assert.Equal("⚠ boom", history[1]);
    }

    [Fact]
    public async Task SuppressedErrorDiscardsTheRunAndStillShowsTheMessage()
    {
        using var workspace = new Workspace();
        var orchestrator = Create(workspace.Display);
        orchestrator.Clock = () => 0;

        Assert.True(orchestrator.HandleCommand(new InputCommand.InterruptOrQuit()));

        await Drive(orchestrator,
            new AgentEvent.ToolUse("Bash", "ls"),
            new AgentEvent.Error("boom"));

        var history = History(workspace.Display);
        Assert.DoesNotContain(history, line => line.StartsWith(Prefix, StringComparison.Ordinal));
        Assert.Contains("⚠ boom", history);
    }

    [Fact]
    public async Task StreamEndAfterToolUseEmitsExactlyOneLine()
    {
        using var workspace = new Workspace();
        var orchestrator = Create(workspace.Display);

        await Drive(orchestrator, new AgentEvent.ToolUse("Bash", "ls"));

        Assert.Single(ToolLines(workspace.Display));
    }

    [Fact]
    public async Task PlainModeWritesOneFullLinePerRunWithoutEllipsis()
    {
        using var workspace = new Workspace(OutputMode.Plain);
        var orchestrator = Create(workspace.Display);
        var longPreview = new string('p', 120);

        await Drive(orchestrator,
            new AgentEvent.ToolUse("Bash", longPreview),
            new AgentEvent.ToolUse("Read", "x"),
            new AgentEvent.ToolResult("tool-1", false),
            new AgentEvent.AssistantText("done"));

        var text = workspace.Writer.ToString();
        Assert.Equal(1, Count(text, Prefix));
        Assert.Contains(longPreview, text);
        Assert.DoesNotContain("…", text);
        Assert.DoesNotContain("tool-1", text);
        Assert.DoesNotContain("✓", text);
        Assert.False(text.Contains('\e'), text);
    }

    [Fact]
    public async Task ResizeRetrimsTheRetainedToolLineWithoutReemittingIt()
    {
        using var workspace = new Workspace();
        var orchestrator = Create(workspace.Display);
        var preview = new string('x', 60);
        workspace.Resize(120, 40);

        await Drive(orchestrator,
            new AgentEvent.ToolUse("Bash", preview),
            new AgentEvent.AssistantText("done"));

        var retained = workspace.Display.History.Snapshot()
            .Single(line => line.Text.StartsWith(Prefix, StringComparison.Ordinal)).Text;
        var historyCount = workspace.Display.History.Snapshot().Count;

        var wide = Assert.Single(workspace.Display.LastFrame, row => row.Contains("Tool Call"));
        Assert.DoesNotContain("…", wide);

        workspace.Resize(80, 24);
        workspace.Display.Transcript.SetStatus("status", "status", Display.HistoryColor.Ok);

        var narrow = Assert.Single(workspace.Display.LastFrame, row => row.Contains("Tool Call"));
        Assert.Contains("…", narrow); // re-trimmed to the narrower content width
        Assert.NotEqual(wide, narrow);
        Assert.Equal(historyCount, workspace.Display.History.Snapshot().Count);
        Assert.Equal(retained, workspace.Display.History.Snapshot()
            .Single(line => line.Text.StartsWith(Prefix, StringComparison.Ordinal)).Text);
    }

    // ── Helpers ────────────────────────────────────────────────────

    private static Orchestrator Create(Display display) => OrchestratorTestSeams.Create(
        audioSourceFactory: null!,
        transcriptionService: null!,
        cliArgs: CliArgs.Parse([]),
        agentService: new QuietAgent(),
        display: display,
        micMonitor: new AudioLevelMonitor(),
        logger: NullLogger<Orchestrator>.Instance);

    private static async Task Drive(Orchestrator orchestrator, params AgentEvent[] events)
    {
        using var lifetime = new CancellationTokenSource();
        await orchestrator.ConsumeAgentEventsAsync(Scripted(events), lifetime);
    }

    private static async IAsyncEnumerable<AgentEvent> Scripted(
        IEnumerable<AgentEvent> events, [EnumeratorCancellation] CancellationToken ct = default)
    {
        foreach (var evt in events)
        {
            ct.ThrowIfCancellationRequested();
            yield return evt;
        }

        await Task.CompletedTask;
    }

    private static string[] History(Display display)
        => display.History.Snapshot().Select(line => line.Text).ToArray();

    private static string[] ToolLines(Display display)
        => History(display).Where(text => text.StartsWith(Prefix, StringComparison.Ordinal)).ToArray();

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

    /// <summary>One internal display plus its writer and a mutable window size.</summary>
    private sealed class Workspace : IDisposable
    {
        private (int Width, int Height) _size = (80, 24);

        public Workspace(OutputMode mode = OutputMode.Interactive)
        {
            Display = new Display(Writer, () => _size, mode, () => mode == OutputMode.Interactive);
            Display.Start(WorkspaceHelp.Compose(CliArgs.Parse([]), keyboardAvailable: true));
        }

        public StringWriter Writer { get; } = new();
        public Display Display { get; }

        public void Resize(int width, int height) => _size = (width, height);

        public void Dispose()
        {
            Display.Dispose();
            Writer.Dispose();
        }
    }

    private sealed class QuietAgent : AgentService
    {
        public override bool ContinueSession => false;

        public override IAsyncEnumerable<AgentEvent> RunAsync(CancellationToken ct = default)
            => throw new NotSupportedException("the test drives ConsumeAgentEventsAsync directly");

        public override void Send(string sentence) { }

        public override bool Interrupt() => true;

        public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) => [];

        public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages() => [];

        public override void VerifyAvailable() { }
    }
}
