using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// Key classification and dispatch for the input box: printable keys insert,
/// Enter submits, Backspace deletes, Esc cancels, and every key owned by an
/// earlier feature stays with it. Typed keys are accepted only on the focused
/// input pane, and a failing handler never faults the key loop.
/// </summary>
public class TypedInputTests
{
    private static readonly ConsoleKeyInfo EnterKey =
        new('\r', ConsoleKey.Enter, shift: false, alt: false, control: false);
    private static readonly ConsoleKeyInfo EscapeKey =
        new('\u001b', ConsoleKey.Escape, shift: false, alt: false, control: false);
    private static readonly ConsoleKeyInfo BackspaceKey =
        new('\b', ConsoleKey.Backspace, shift: false, alt: false, control: false);
    private static readonly ConsoleKeyInfo TabKey =
        new('\t', ConsoleKey.Tab, shift: false, alt: false, control: false);
    private static readonly ConsoleKeyInfo CtrlC =
        new('\u0003', ConsoleKey.C, shift: false, alt: false, control: true);

    // ── Classification (pure) ──────────────────────────────────────

    [Theory]
    [InlineData('a')]
    [InlineData('Z')]
    [InlineData('7')]
    [InlineData(' ')]
    [InlineData('!')]
    public void PrintableCharactersInsert(char character)
    {
        Assert.Equal(TypedKeyKind.Insert, TypedInput.Classify(Char(character)));
    }

    [Fact]
    public void EnterSubmits()
    {
        Assert.Equal(TypedKeyKind.Submit, TypedInput.Classify(EnterKey));
    }

    [Theory]
    [InlineData('\r')]
    [InlineData('\n')]
    public void PastedNewlineSubmitsLikeEnter(char character)
    {
        var pasted = new ConsoleKeyInfo(character, ConsoleKey.NoName, false, false, false);
        Assert.Equal(TypedKeyKind.Submit, TypedInput.Classify(pasted));
    }

    [Fact]
    public void BackspaceDeletes()
    {
        Assert.Equal(TypedKeyKind.Backspace, TypedInput.Classify(BackspaceKey));
    }

    [Fact]
    public void EscapeCancels()
    {
        Assert.Equal(TypedKeyKind.Cancel, TypedInput.Classify(EscapeKey));
    }

    [Fact]
    public void TabIsNeverConsumed()
    {
        Assert.Equal(TypedKeyKind.Ignored, TypedInput.Classify(TabKey));
    }

    [Fact]
    public void ArrowsHomeEndDeleteFunctionKeysAndControlCombinationsAreIgnored()
    {
        var ignored = new[]
        {
            new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false),
            new ConsoleKeyInfo('\0', ConsoleKey.DownArrow, false, false, false),
            new ConsoleKeyInfo('\0', ConsoleKey.Home, false, false, false),
            new ConsoleKeyInfo('\0', ConsoleKey.End, false, false, false),
            new ConsoleKeyInfo('\0', ConsoleKey.Delete, false, false, false),
            new ConsoleKeyInfo('\0', ConsoleKey.F1, false, false, false),
            new ConsoleKeyInfo('\u0001', ConsoleKey.A, false, false, true),
            new ConsoleKeyInfo('x', ConsoleKey.X, false, true, false),
        };

        Assert.All(ignored, key => Assert.Equal(TypedKeyKind.Ignored, TypedInput.Classify(key)));
    }

    [Fact]
    public void EveryTypedKeyKindIsPinned()
    {
        // A new kind must be added to the dispatch in Orchestrator.HandleTypedKey;
        // this pin fails before the unreachable arm could silently swallow it.
        var kinds = Enum.GetValues<TypedKeyKind>().OrderBy(kind => kind).ToArray();
        var expected = new[]
        {
            TypedKeyKind.Insert, TypedKeyKind.Backspace, TypedKeyKind.Submit,
            TypedKeyKind.Cancel, TypedKeyKind.Ignored,
        }.OrderBy(kind => kind).ToArray();

        Assert.Equal(expected, kinds);
    }

    // ── Dispatch ───────────────────────────────────────────────────

    [Fact]
    public void TypingIsAcceptedOnTheInputPaneAtStartup()
    {
        var (orchestrator, display, _) = Create();
        Assert.Equal(FocusPane.Input, display.CurrentFocus);

        orchestrator.HandleKey(Char('h'));
        orchestrator.HandleKey(Char('i'));
        Assert.Equal("hi", display.Input.Draft);

        orchestrator.HandleKey(BackspaceKey);
        Assert.Equal("h", display.Input.Draft);

        orchestrator.HandleKey(EnterKey);
        Assert.Equal("", display.Input.Draft);
        Assert.Equal(new[] { "h" }, orchestrator.InputQueue.Snapshot().Select(line => line.Text));
    }

    [Fact]
    public void TypingWhileAnotherPaneIsFocusedLeavesTheDraftUntouched()
    {
        var (orchestrator, display, _) = Create();

        orchestrator.HandleKey(TabKey); // input -> sidebar
        Assert.Equal(FocusPane.Sidebar, display.CurrentFocus);

        orchestrator.HandleKey(Char('x'));
        orchestrator.HandleKey(EnterKey);

        Assert.Equal("", display.Input.Draft);
        Assert.Empty(orchestrator.InputQueue.Snapshot());
    }

    [Fact]
    public void EscapeWithAnEmptyBoxDoesNothing()
    {
        var (orchestrator, display, _) = Create();

        Assert.True(orchestrator.HandleKey(EscapeKey));
        Assert.Equal("", display.Input.Draft);
        Assert.Empty(orchestrator.InputQueue.Snapshot());
    }

    [Fact]
    public void CtrlCInterruptKeepsTheDraftAndSecondPressDiscardsIt()
    {
        var (orchestrator, display, _) = Create();
        var clock = 0L;
        orchestrator.Clock = () => clock;

        foreach (var character in "keep")
            orchestrator.HandleKey(Char(character));
        Assert.Equal("keep", display.Input.Draft);

        Assert.True(orchestrator.HandleKey(CtrlC)); // nothing in flight: idle quit armed
        Assert.Equal("keep", display.Input.Draft);

        clock = 100;
        Assert.False(orchestrator.HandleKey(CtrlC)); // second press quits
        Assert.Equal("", display.Input.Draft);
        Assert.Empty(orchestrator.InputQueue.Snapshot());
    }

    [Fact]
    public void TypingNeverTogglesMuteOrCyclesFocus()
    {
        var (orchestrator, display, _) = Create();
        orchestrator.RenderStatus();
        Assert.DoesNotContain("🔇 muted", display.Transcript.LastMeters);

        orchestrator.HandleKey(Char('a'));
        orchestrator.HandleKey(new ConsoleKeyInfo('\0', ConsoleKey.UpArrow, false, false, false));

        orchestrator.RenderStatus();
        Assert.DoesNotContain("🔇 muted", display.Transcript.LastMeters);
        Assert.Equal(FocusPane.Input, display.CurrentFocus);
        Assert.Equal("a", display.Input.Draft);
    }

    [Fact]
    public async Task HandlerFailureIsReportedAndDoesNotFaultTheLoop()
    {
        var agent = new StubAgent { OnSend = _ => throw new NotSupportedException("backend failed") };
        var (orchestrator, _, logger) = Create(agent);
        orchestrator.InputQueue.MarkReady();

        var keys = new Queue<ConsoleKeyInfo>([Char('x'), EnterKey]);
        orchestrator.ReadKey = () => keys.Count > 0
            ? keys.Dequeue()
            : throw new InvalidOperationException("stdin ended");

        using var cts = new CancellationTokenSource();
        var loop = orchestrator.RunKeyLoopAsync(cts, () => { });

        Assert.Contains(logger.Entries,
            entry => entry.Level == LogLevel.Error && entry.Message.Contains("key handling failed"));
        Assert.False(loop.IsCompleted);

        cts.Cancel();
        await loop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(loop.IsCompletedSuccessfully);
    }

    // ── Helpers ────────────────────────────────────────────────────

    private static ConsoleKeyInfo Char(char character) =>
        new(character, ConsoleKey.NoName, shift: false, alt: false, control: false);

    private static (Orchestrator Orchestrator, Display Display, ListLogger<Orchestrator> Logger)
        Create(StubAgent? agent = null)
    {
        agent ??= new StubAgent();
        var display = new Display(TextWriter.Null, () => (120, 40), interactive: true);
        var mic = new AudioLevelMonitor();
        var factory = new AudioSourceFactory(NullLoggerFactory.Instance, display);
        var logger = new ListLogger<Orchestrator>();
        var orchestrator = new Orchestrator(
            audioSourceFactory: factory,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse([]),
            agentService: agent,
            display: display,
            micMonitor: mic,
            logger: logger);
        return (orchestrator, display, logger);
    }
}

/// <summary>A recording agent for key-dispatch and delivery tests.</summary>
internal sealed class StubAgent : AgentService
{
    public List<string> Sent { get; } = [];
    public bool InterruptInFlight { get; set; }
    public Action<string>? OnSend { get; set; }

    public override bool ContinueSession => false;
    public override bool Interrupt() => InterruptInFlight;

    public override void Send(string sentence)
    {
        OnSend?.Invoke(sentence);
        Sent.Add(sentence);
    }

    public override void VerifyAvailable() { }
    public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) => [];
    public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages() => [];

    public override IAsyncEnumerable<AgentEvent> RunAsync(CancellationToken ct = default) => Empty();

    private static async IAsyncEnumerable<AgentEvent> Empty()
    {
        await Task.CompletedTask;
        yield break;
    }
}
