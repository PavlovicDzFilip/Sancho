using Sancho.Console.Input;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The key loop's read cadence as the user feels it: a held mute key toggles
/// once, a deliberate second press after the window toggles again, each toggle
/// key keeps its own window, and interrupt presses are never repeat-filtered.
/// </summary>
public class KeyboardInputTests
{
    private static readonly ConsoleKeyInfo MicMuteKey =
        new('\0', ConsoleKey.F2, shift: false, alt: false, control: false);

    private static readonly ConsoleKeyInfo OthersMuteKey =
        new('\0', ConsoleKey.F3, shift: false, alt: false, control: false);

    private static readonly ConsoleKeyInfo CtrlC =
        new('\u0003', ConsoleKey.C, shift: false, alt: false, control: true);

    [Fact]
    public async Task HeldMicMuteKeyDispatchesOneToggle()
    {
        var script = new Script(
            keys: [MicMuteKey, MicMuteKey, MicMuteKey, MicMuteKey, MicMuteKey],
            ticks: [0, 500, 1_000, 1_500, 2_000]);
        using var cts = new CancellationTokenSource();

        var run = script.Keyboard.RunAsync(script.Record, cts.Token);
        await script.Exhausted;
        await cts.CancelAsync();
        await run;

        var command = Assert.Single(script.Dispatched);
        Assert.IsType<InputCommand.ToggleMicMute>(command);
    }

    [Fact]
    public async Task HeldOthersMuteKeyDispatchesOneToggle()
    {
        var script = new Script(
            keys: [OthersMuteKey, OthersMuteKey, OthersMuteKey],
            ticks: [0, 500, 1_000]);
        using var cts = new CancellationTokenSource();

        var run = script.Keyboard.RunAsync(script.Record, cts.Token);
        await script.Exhausted;
        await cts.CancelAsync();
        await run;

        var command = Assert.Single(script.Dispatched);
        Assert.IsType<InputCommand.ToggleOthersMute>(command);
    }

    [Fact]
    public async Task DeliberateSecondMicMutePressAfterTheWindowDispatches()
    {
        var script = new Script(keys: [MicMuteKey, MicMuteKey], ticks: [0, 700]);
        using var cts = new CancellationTokenSource();

        var run = script.Keyboard.RunAsync(script.Record, cts.Token);
        await script.Exhausted;
        await cts.CancelAsync();
        await run;

        Assert.Equal(2, script.Dispatched.Count);
        Assert.All(script.Dispatched, c => Assert.IsType<InputCommand.ToggleMicMute>(c));
    }

    [Fact]
    public async Task DeliberateSecondOthersPressAfterTheWindowDispatches()
    {
        var script = new Script(keys: [OthersMuteKey, OthersMuteKey], ticks: [0, 700]);
        using var cts = new CancellationTokenSource();

        var run = script.Keyboard.RunAsync(script.Record, cts.Token);
        await script.Exhausted;
        await cts.CancelAsync();
        await run;

        Assert.Equal(2, script.Dispatched.Count);
        Assert.All(script.Dispatched, c => Assert.IsType<InputCommand.ToggleOthersMute>(c));
    }

    [Fact]
    public async Task MuteRepeatWindowsAreIndependentPerKey()
    {
        // F2@0 dispatches; F3@100 dispatches on its own clock. F2@200 and
        // F3@300 are held-key repeats of their own key. F2@1000 and F3@1100
        // are exactly 700 ms after their own key's last event, so both dispatch.
        var script = new Script(
            keys: [MicMuteKey, OthersMuteKey, MicMuteKey, OthersMuteKey, MicMuteKey, OthersMuteKey],
            ticks: [0, 100, 200, 300, 1_000, 1_100]);
        using var cts = new CancellationTokenSource();

        var run = script.Keyboard.RunAsync(script.Record, cts.Token);
        await script.Exhausted;
        await cts.CancelAsync();
        await run;

        Assert.Collection(
            script.Dispatched,
            c => Assert.IsType<InputCommand.ToggleMicMute>(c),
            c => Assert.IsType<InputCommand.ToggleOthersMute>(c),
            c => Assert.IsType<InputCommand.ToggleMicMute>(c),
            c => Assert.IsType<InputCommand.ToggleOthersMute>(c));
    }

    [Fact]
    public async Task InterruptPressesAreNeverRepeatFiltered()
    {
        var script = new Script(keys: [CtrlC, CtrlC], ticks: [100, 200]);
        using var cts = new CancellationTokenSource();

        var run = script.Keyboard.RunAsync(script.Record, cts.Token);
        await script.Exhausted;
        await cts.CancelAsync();
        await run;

        Assert.Equal(2, script.Dispatched.Count);
        Assert.All(script.Dispatched, c => Assert.IsType<InputCommand.InterruptOrQuit>(c));
    }

    [Fact]
    public async Task InterruptAndScrollDoNotResetEitherMuteWindow()
    {
        // F2@0 dispatch, F2@500 suppressed but slides the mic clock to 500;
        // F3@600 dispatches on its own clock. The Ctrl+C and the scroll never
        // touch either clock, so F2@1200 and F3@1300 are exactly 700 ms after
        // their own last event and dispatch.
        var script = new Script(
            keys:
            [
                MicMuteKey, MicMuteKey, OthersMuteKey, CtrlC,
                new ConsoleKeyInfo('\0', ConsoleKey.DownArrow, false, false, false),
                MicMuteKey, OthersMuteKey,
            ],
            ticks: [0, 500, 600, 1_200, 1_300]);
        using var cts = new CancellationTokenSource();

        var run = script.Keyboard.RunAsync(script.Record, cts.Token);
        await script.Exhausted;
        await cts.CancelAsync();
        await run;

        Assert.Collection(
            script.Dispatched,
            c => Assert.IsType<InputCommand.ToggleMicMute>(c),
            c => Assert.IsType<InputCommand.ToggleOthersMute>(c),
            c => Assert.IsType<InputCommand.InterruptOrQuit>(c),
            c => Assert.IsType<InputCommand.Scroll>(c),
            c => Assert.IsType<InputCommand.ToggleMicMute>(c),
            c => Assert.IsType<InputCommand.ToggleOthersMute>(c));
    }

    [Fact]
    public async Task TabIsDispatchedAndOtherUnboundKeysAreNot()
    {
        var script = new Script(
            keys:
            [
                new ConsoleKeyInfo('\0', ConsoleKey.LeftArrow, false, false, false),
                new ConsoleKeyInfo('\t', ConsoleKey.Tab, false, false, false),
            ],
            ticks: []);
        using var cts = new CancellationTokenSource();

        var run = script.Keyboard.RunAsync(script.Record, cts.Token);
        await script.Exhausted;
        await cts.CancelAsync();
        await run;

        Assert.Collection(script.Dispatched, command => Assert.IsType<InputCommand.FocusNext>(command));
    }

    [Fact]
    public async Task HandlerFalseStopsTheLoop()
    {
        var script = new Script(keys: [MicMuteKey, MicMuteKey], ticks: [0, 100]);

        var run = script.Keyboard.RunAsync(_ => false, CancellationToken.None);
        await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(1, script.ReadCount);
        Assert.Empty(script.Dispatched);
    }

    [Fact]
    public async Task RedirectedInputWaitsForCancellation()
    {
        var script = new Script(keys: [], ticks: [], available: false);
        using var cts = new CancellationTokenSource();

        var run = script.Keyboard.RunAsync(script.Record, cts.Token);
        Assert.False(run.IsCompleted);
        Assert.Equal(0, script.ReadCount);

        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(0, script.ReadCount);
    }

    [Fact]
    public async Task ReadKeyInvalidOperationWaitsForCancellation()
    {
        var script = new Script(keys: [], ticks: []);
        using var cts = new CancellationTokenSource();

        var run = script.Keyboard.RunAsync(script.Record, cts.Token);
        await script.Exhausted;
        Assert.False(run.IsCompleted);

        await cts.CancelAsync();
        await run.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Empty(script.Dispatched);
    }

    /// <summary>
    /// A scripted console: returns queued keys, then reports exhaustion and
    /// throws the way a console does when stdin is no longer interactive.
    /// </summary>
    private sealed class Script
    {
        private readonly Queue<ConsoleKeyInfo> _keys;
        private readonly Queue<long> _ticks;
        private readonly TaskCompletionSource _exhausted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Script(
            IEnumerable<ConsoleKeyInfo> keys, IEnumerable<long> ticks, bool available = true)
        {
            _keys = new Queue<ConsoleKeyInfo>(keys);
            _ticks = new Queue<long>(ticks);
            Keyboard = new KeyboardInput(available);
            Keyboard.ReadKey = ReadKey;
            Keyboard.Clock = NextTick;
        }

        public KeyboardInput Keyboard { get; }
        public List<InputCommand> Dispatched { get; } = [];
        public int ReadCount { get; private set; }
        public Task Exhausted => _exhausted.Task;

        public bool Record(InputCommand command)
        {
            Dispatched.Add(command);
            return true;
        }

        private ConsoleKeyInfo ReadKey()
        {
            ReadCount++;
            if (_keys.Count > 0)
                return _keys.Dequeue();

            _exhausted.TrySetResult();
            throw new InvalidOperationException("end of script");
        }

        private long NextTick() => _ticks.Count > 0 ? _ticks.Dequeue() : 0;
    }
}
