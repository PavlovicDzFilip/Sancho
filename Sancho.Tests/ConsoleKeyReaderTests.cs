using System.Diagnostics;
using Sancho.Console.Input;
using Xunit;

namespace Sancho.Tests;

public class ConsoleKeyReaderTests
{
    private static ConsoleKeyInfo Code(char value) => new(value, ConsoleKey.NoName, false, false, false);
    private static readonly ConsoleKeyInfo ControlC = new('\u0003', ConsoleKey.C, false, false, true);

    [Fact]
    public async Task ReadLoopStopsOnQuitWithoutCommitting()
    {
        var controller = new TypedInputController();
        var keys = new Queue<ConsoleKeyInfo>(new[] { Code('a'), ControlC });
        var reader = new ConsoleKeyReader(() => keys.Dequeue(), isInteractive: true);
        var committed = new List<string?>();
        var handled = 0;

        var task = reader.RunAsync(key =>
        {
            handled++;
            var outcome = controller.Feed(key, out var text);
            committed.Add(text);
            return outcome != TypedKeyOutcome.Quit;
        }, CancellationToken.None);

        await task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(2, handled);
        Assert.Equal(new string?[] { null, null }, committed);
        Assert.Equal("a", controller.Draft);
    }

    [Fact]
    public async Task RunAsyncReturnsPromptlyWhileReadKeyIsBlocked()
    {
        using var release = new ManualResetEventSlim(false);
        var calls = 0;
        var reader = new ConsoleKeyReader(() =>
        {
            if (Interlocked.Increment(ref calls) == 1)
                release.Wait(TimeSpan.FromSeconds(10));
            return ControlC;
        }, isInteractive: true);

        var stopwatch = Stopwatch.StartNew();
        var task = reader.RunAsync(
            key => key.Key != ConsoleKey.C || (key.Modifiers & ConsoleModifiers.Control) == 0,
            CancellationToken.None);
        stopwatch.Stop();

        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(2),
            $"RunAsync blocked the caller for {stopwatch.Elapsed}.");
        await Task.Delay(50, TestContext.Current.CancellationToken);
        Assert.False(task.IsCompleted);

        release.Set();
        await task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task HandlerFailureIsReportedAndDoesNotFaultTheLoop()
    {
        var observed = new List<Exception>();
        var calls = 0;
        var keys = new Queue<ConsoleKeyInfo>(new[] { Code('a'), Code('b') });
        var reader = new ConsoleKeyReader(() => keys.Dequeue(), isInteractive: true);

        var task = reader.RunAsync(key =>
        {
            calls++;
            if (calls == 1)
                throw new Exception("transient rendering failure");
            return false;
        }, CancellationToken.None, observed.Add);

        await task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(task.IsFaulted);
        Assert.Equal(2, calls);
        Assert.Single(observed);
        Assert.Equal("transient rendering failure", observed[0].Message);
    }

    [Fact]
    public async Task UnusableInputIsReportedAndStopsReadingWithoutFaulting()
    {
        var reported = new TaskCompletionSource<Exception>(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new ConsoleKeyReader(() => Code('a'), isInteractive: true);
        using var cts = new CancellationTokenSource();

        var task = reader.RunAsync(
            _ => throw new IOException("console gone"),
            cts.Token,
            ex => reported.TrySetResult(ex));

        var observed = await reported.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.IsType<IOException>(observed);
        Assert.False(task.IsFaulted);

        cts.Cancel();
        await task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task NonInteractiveReaderWaitsForCancellationWithoutReading()
    {
        var read = false;
        var reader = new ConsoleKeyReader(
            () => { read = true; return Code('a'); },
            isInteractive: false);

        using var cts = new CancellationTokenSource();
        var task = reader.RunAsync(_ => true, cts.Token);
        Assert.False(task.IsCompleted);

        cts.Cancel();
        await task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(read);
    }

    [Fact]
    public async Task ReadKeyFailureDegradesToWaitingForCancellation()
    {
        var attempted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = new ConsoleKeyReader(() =>
        {
            attempted.TrySetResult();
            throw new InvalidOperationException("stdin gone");
        }, isInteractive: true);

        using var cts = new CancellationTokenSource();
        var task = reader.RunAsync(_ => true, cts.Token);

        await attempted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(task.IsCompleted);

        cts.Cancel();
        await task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
    }
}
