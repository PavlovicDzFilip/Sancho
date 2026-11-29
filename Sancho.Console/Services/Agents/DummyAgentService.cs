using System.Runtime.CompilerServices;
using System.Threading.Channels;

namespace Sancho.Console.Agents;

/// <summary>Local transcription check: echo recognized speech without a CLI or account.</summary>
public sealed class DummyAgentService : AgentService
{
    private readonly object _gate = new();
    private readonly Channel<string> _input = Channel.CreateUnbounded<string>();
    private bool _started;
    private bool _ready;
    private CancellationToken _lifetime;
    private CancellationTokenSource? _activeTurn;

    /// <summary>Test seam: keeps a turn open long enough to interrupt it; zero in production.</summary>
    internal TimeSpan TurnDelay { get; set; }

    public override bool ContinueSession => false;
    public override void VerifyAvailable() { }

    public override bool Interrupt()
    {
        var turn = Volatile.Read(ref _activeTurn);
        if (turn is null)
            return false;
        try
        {
            // Cancel off the caller's thread, matching the real backends' contract.
            _ = turn.CancelAsync();
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false; // the turn ended between the read and the cancel
        }
    }
    public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) => [];
    public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages() => [];

    public override void Send(string sentence)
    {
        lock (_gate)
        {
            if (!_ready || _lifetime.IsCancellationRequested)
                throw new InvalidOperationException("Dummy assistant is not ready to accept speech.");
            _ready = false;
            if (!_input.Writer.TryWrite(sentence))
                throw new InvalidOperationException("Dummy assistant has stopped.");
        }
    }

    public override async IAsyncEnumerable<AgentEvent> RunAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        lock (_gate)
        {
            if (_started) throw new InvalidOperationException("Dummy assistant can only run once.");
            _started = true;
            _lifetime = ct;
        }
        try
        {
            ct.ThrowIfCancellationRequested();
            lock (_gate) _ready = true;
            yield return AgentEvent.Ready.Instance;
            await foreach (var sentence in _input.Reader.ReadAllAsync(ct))
            {
                ct.ThrowIfCancellationRequested();
                var turnCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                Interlocked.Exchange(ref _activeTurn, turnCts);
                bool interrupted;
                try
                {
                    yield return AgentEvent.TurnStart.Instance;
                    yield return new AgentEvent.AssistantText(sentence);
                    interrupted = await WaitForTurnAsync(turnCts.Token, ct);
                }
                finally
                {
                    Interlocked.Exchange(ref _activeTurn, null);
                    turnCts.Dispose();
                }

                yield return interrupted ? AgentEvent.TurnInterrupted.Instance : AgentEvent.TurnComplete.Instance;
                ct.ThrowIfCancellationRequested();
                lock (_gate) _ready = true;
                yield return AgentEvent.Ready.Instance;
            }
        }
        finally
        {
            Interlocked.Exchange(ref _activeTurn, null);
            lock (_gate)
            {
                _ready = false;
                _input.Writer.TryComplete();
            }
        }
    }

    /// <summary>Holds the turn open for the test delay and reports whether it was interrupted.</summary>
    private async Task<bool> WaitForTurnAsync(CancellationToken turnToken, CancellationToken runToken)
    {
        if (TurnDelay <= TimeSpan.Zero)
            return turnToken.IsCancellationRequested && !runToken.IsCancellationRequested;
        try
        {
            await Task.Delay(TurnDelay, turnToken);
            return false;
        }
        catch (OperationCanceledException) when (turnToken.IsCancellationRequested && !runToken.IsCancellationRequested)
        {
            return true;
        }
    }
}
