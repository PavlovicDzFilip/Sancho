using System.Text;

namespace Sancho.Console.Orchestration;

/// <summary>
/// Appends one flushed line per utterance to the dated notes file. Isolated
/// from the orchestrator so the temp-file behaviour is testable on its own.
/// </summary>
internal sealed class NotesFile : IDisposable
{
    private readonly StreamWriter _writer;

    public NotesFile(string path)
    {
        _writer = new StreamWriter(path, append: true, Encoding.UTF8) { AutoFlush = true };
    }

    /// <summary>Writes one complete line and flushes it immediately.</summary>
    public void Append(string text) => _writer.WriteLine(text);

    public void Dispose() => _writer.Dispose();
}
