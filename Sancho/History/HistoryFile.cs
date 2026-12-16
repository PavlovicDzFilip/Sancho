using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Sancho.History;

internal sealed class HistoryFile(string path)
{
    public const long TrimAboveBytes = 1024 * 1024;
    public const long TrimToBelowBytes = 750 * 1024;

    private static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public string Path => path;

    public IReadOnlyList<HistoryEvent> Load(DateTimeOffset now)
    {
        if (!File.Exists(path))
        {
            return [];
        }

        var text = File.ReadAllText(path, Encoding.UTF8);
        var events = new List<HistoryEvent>();
        foreach (var line in Lines(text))
        {
            if (Parse(line) is { } historyEvent)
            {
                events.Add(historyEvent);
            }
        }

        // A crash can leave the last line cut short; the next event must start on a line of its own.
        if (text.Length > 0 && !text.EndsWith('\n'))
        {
            File.AppendAllText(path, "\n");
        }

        if (events.LastOrDefault(historyEvent => historyEvent is TurnStarted or TurnEnded) is TurnStarted)
        {
            // Sancho stopped while this Turn was running.
            var interrupted = new TurnEnded(now, TurnOutcome.Interrupted, null);
            Append(interrupted);
            events.Add(interrupted);
        }

        return events;
    }

    public void Append(HistoryEvent historyEvent)
    {
        var folder = System.IO.Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(folder))
        {
            Directory.CreateDirectory(folder);
        }

        File.AppendAllText(path, JsonSerializer.Serialize<HistoryEvent>(historyEvent, Options) + "\n");
        if (new FileInfo(path).Length > TrimAboveBytes)
        {
            Trim();
        }
    }

    private void Trim()
    {
        var entries = new List<List<string>>();
        var inTurn = false;
        foreach (var line in Lines(File.ReadAllText(path, Encoding.UTF8)))
        {
            if (Parse(line) is not { } historyEvent)
            {
                continue;
            }

            if (historyEvent is TurnStarted)
            {
                entries.Add([line]);
                inTurn = true;
            }
            else if (inTurn)
            {
                entries[^1].Add(line);
                inTurn = historyEvent is not TurnEnded;
            }
            else
            {
                entries.Add([line]);
            }
        }

        // The + 1 is the newline that follows each line.
        var sizes = entries.Select(entry => entry.Sum(line => Encoding.UTF8.GetByteCount(line) + 1)).ToList();
        var total = sizes.Sum(size => (long)size);
        var first = 0;
        while (total >= TrimToBelowBytes)
        {
            total -= sizes[first];
            first++;
        }

        // The rewrite goes to a temporary file first, so a crash mid-write can't lose the History.
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, string.Concat(entries.Skip(first).SelectMany(entry => entry).Select(line => line + "\n")));
        File.Move(temporary, path, overwrite: true);
    }

    private static IEnumerable<string> Lines(string text) =>
        text.Split('\n').Select(line => line.TrimEnd('\r')).Where(line => line.Length > 0);

    private static HistoryEvent? Parse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<HistoryEvent>(line, Options);
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
