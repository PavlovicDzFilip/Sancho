using System.Text;

namespace Sancho.Console.Orchestration;

/// <summary>
/// One notes-mode writer: opens the dated notes file in the agent's directory,
/// appends one line per utterance, and reports an IO failure to its owner.
/// </summary>
internal sealed class NotesFile : IDisposable
{
    private StreamWriter? _writer;

    internal void Open(string path)
        => _writer = new StreamWriter(path, append: true, Encoding.UTF8) { AutoFlush = true };

    /// <summary>Attaches an already-open writer (test seam); same append contract.</summary>
    internal void Attach(StreamWriter writer) => _writer = writer;

    /// <summary>Appends one line; false with the message when the write fails.</summary>
    internal bool TryAppend(string text, out string? error)
    {
        try
        {
            _writer!.WriteLine(text);
            error = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or ObjectDisposedException)
        {
            error = ex.Message;
            return false;
        }
    }

    public void Dispose() => _writer?.Dispose();
}
