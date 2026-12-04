using Sancho.Console.Input;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// The key loop's read cadence as the user feels it: a held mute key toggles
/// once, a deliberate second press after the window toggles again, and
/// interrupt presses are never repeat-filtered.
/// </summary>
public class KeyboardInputTests
{
    private static readonly ConsoleKeyInfo MuteKey =
        new('\0', ConsoleKey.F2, shift: false, alt: false, control: false);

    private static readonly ConsoleKeyInfo CtrlC =
        new('\u0003', ConsoleKey.C, shift: false, alt: false, control: true);

    [Fact]
    public async Task HeldMuteKeyDispatchesOneToggle()
    {
        var script = new Script(
            keys: [MuteKey, MuteKey, MuteKey, MuteKey, MuteKey],
            ticks: [0, 500, 1_000, 1_500, 2_000]);
        using var cts = new CancellationTokenSource();

        var run = script.Keyboard.RunAsync(script.Record, cts.Token);
        await script.Exhausted;
        await cts.CancelAsync();
        await run;

        var command = Assert.Single(script.Dispatched);
        Assert.IsType<InputCommand.ToggleMute>(command);
    }

    [Fact]
    public async Task DeliberateSecondMutePressAfterTheWindowDispatches()
    {
        var script = new Script(keys: [MuteKey, MuteKey], ticks: [0, 700]);
        using var cts = new CancellationTokenSource();

        var run = script.Keyboard.RunAsync(script.Record, cts.Token);
        await script.Exhausted;
        await cts.CancelAsync();
        await run;

        Assert.Equal(2, script.Dispatched.Count);
        Assert.All(script.Dispatched, c => Assert.IsType<InputCommand.ToggleMute>(c));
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
    public async Task InterruptPressDoesNotResetTheMuteRepeatWindow()
    {
        // F2@0 dispatch, F2@500 suppressed but slides to 500, Ctrl+C@600 does
        // not touch the mute clock, F2@1200 is exactly 700 ms after the last
        // F2 event so it dispatches.
        var script = new Script(
            keys: [MuteKey, MuteKey, CtrlC, MuteKey],
            ticks: [0, 500, 1_200]);
        using var cts = new CancellationTokenSource();

        var run = script.Keyboard.RunAsync(script.Record, cts.Token);
        await script.Exhausted;
        await cts.CancelAsync();
        await run;

        Assert.Collection(
            script.Dispatched,
            c => Assert.IsType<InputCommand.ToggleMute>(c),
            c => Assert.IsType<InputCommand.InterruptOrQuit>(c),
            c => Assert.IsType<InputCommand.ToggleMute>(c));
    }

    [Fact]
    public async Task IgnoredKeysAreNotDispatched()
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

        Assert.Empty(script.Dispatched);
    }

    [Fact]
    public async Task HandlerFalseStopsTheLoop()
    {
        var script = new Script(keys: [MuteKey, MuteKey], ticks: [0, 100]);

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
