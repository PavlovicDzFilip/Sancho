using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Sancho.History;
using Sancho.Providers;

namespace Sancho.Tests;

// Thread-safe, because InlineMainThread runs the Agent's Turn code on thread-pool threads.
internal sealed class FakeConversation(string? id) : IConversation
{
    private readonly Channel<string> _texts = Channel.CreateUnbounded<string>();
    private readonly Channel<HistoryEvent> _events = Channel.CreateUnbounded<HistoryEvent>();
    private volatile string? _id = id;
    private volatile bool _canResume = true;
    private volatile bool _isDisposed;

    public string? Id
    {
        get => _id;
        set => _id = value;
    }

    public bool CanResume
    {
        get => _canResume;
        set => _canResume = value;
    }

    public bool IsDisposed => _isDisposed;

    public IAsyncEnumerable<HistoryEvent> RunTurn(string text, CancellationToken cancellationToken) => Events(text, cancellationToken);

    // Events for the running Turn, or the next one if none runs; a TurnEnded ends that Turn.
    public void Send(params HistoryEvent[] events)
    {
        foreach (var historyEvent in events)
        {
            _events.Writer.TryWrite(historyEvent);
        }
    }

    public void End(TurnOutcome outcome = TurnOutcome.Completed, string? error = null) =>
        Send(new TurnEnded(DateTimeOffset.UtcNow, outcome, error));

    // The text of the next Turn, waiting up to 30 seconds for it.
    public async Task<string> NextTextAsync() => await _texts.Reader.ReadAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(30));

    public bool HasUnreadText => _texts.Reader.TryPeek(out _);

    public void Dispose() => _isDisposed = true;

    private async IAsyncEnumerable<HistoryEvent> Events(string text, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        _texts.Writer.TryWrite(text);
        while (true)
        {
            HistoryEvent next;
            try
            {
                next = await _events.Reader.ReadAsync(cancellationToken);
            }
            catch (OperationCanceledException)
            {
                next = new TurnEnded(DateTimeOffset.UtcNow, TurnOutcome.Interrupted, null);
            }

            yield return next;
            if (next is TurnEnded)
            {
                yield break;
            }
        }
    }
}
