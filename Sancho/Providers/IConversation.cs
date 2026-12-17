using Sancho.History;

namespace Sancho.Providers;

// One Agent's Conversation with its Provider. The Agent never starts a Turn while another of its Turns is running.
// Dispose stops whatever the Conversation has running, killing its process tree at once.
internal interface IConversation : IDisposable
{
    // Null until the Provider has named the Conversation: Claude Code knows the ID before the first Turn, Codex and Cursor Agent learn it during it.
    string? Id { get; }

    // False once the Provider has said this Conversation can't be resumed. The Agent then starts a new one on its next Turn.
    bool CanResume { get; }

    // Sends the text as one Turn and streams what happens: answers and Tool calls, then TurnEnded, always last, also when the Turn fails.
    // Cancelling the token stops the Turn, which then ends as interrupted.
    IAsyncEnumerable<HistoryEvent> RunTurn(string text, CancellationToken cancellationToken);
}
