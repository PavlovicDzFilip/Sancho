using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Sancho.History;

namespace Sancho.Providers;

internal sealed class ClaudeCodeConversation(
    string executable, string directory, PermissionOption permission, string? conversationId, TimeProvider time, ILogger logger) : IConversation
{
    private static readonly TimeSpan StopTimeout = TimeSpan.FromSeconds(3);

    // The fields a Tool call's summary is taken from, in the order they're tried.
    private static readonly string[] SummaryFields = ["command", "file_path", "path", "pattern", "query", "description"];

    private readonly Lock _gate = new();
    private ProviderProcess? _process;          // guarded by _gate
    private bool _disposed;                     // guarded by _gate
    private bool _resume = conversationId is not null;   // only the first process of a new Conversation names it with --session-id

    // Sancho chooses a new Conversation's ID, so it is known before the first Turn.
    public string? Id { get; } = conversationId ?? Guid.NewGuid().ToString();

    public bool CanResume { get; private set; } = true;

    public async IAsyncEnumerable<HistoryEvent> RunTurn(string text, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        // The Turn runs in a method of its own because C# can't yield inside a try block that has a catch.
        var events = Channel.CreateUnbounded<HistoryEvent>();
        var running = RunTurnAsync(text, events.Writer, cancellationToken);

        // Not cancelled with the Turn: a stopped Turn still ends with its TurnEnded.
        await foreach (var turnEvent in events.Reader.ReadAllAsync(CancellationToken.None).ConfigureAwait(false))
        {
            yield return turnEvent;
        }

        await running.ConfigureAwait(false);
    }

    public void Dispose()
    {
        ProviderProcess? process;
        lock (_gate)
        {
            _disposed = true;
            process = _process;
            _process = null;
        }

        process?.Dispose();
    }

    // Returns the Turn's TurnEnded, after writing it to events, or null when the lines ended before the Turn did.
    internal async Task<TurnEnded?> ReadTurnAsync(
        ChannelReader<string> lines, Func<string, Task> write, Action kill, ChannelWriter<HistoryEvent> events, CancellationToken cancellationToken)
    {
        var interrupted = false;
        CancellationTokenSource? deadline = null;
        try
        {
            while (true)
            {
                string line;
                try
                {
                    line = await lines.ReadAsync(deadline?.Token ?? cancellationToken).ConfigureAwait(false);
                }
                catch (ChannelClosedException)
                {
                    return null;
                }
                catch (OperationCanceledException) when (!interrupted)
                {
                    interrupted = true;

                    // Made before the write, so the deadline is running by the time the interrupt has been written.
                    deadline = new CancellationTokenSource(StopTimeout, time);
                    await write(InterruptLine()).ConfigureAwait(false);
                    continue;
                }
                catch (OperationCanceledException)
                {
                    kill();
                    var stopped = new TurnEnded(time.GetUtcNow(), TurnOutcome.Interrupted, null);
                    events.TryWrite(stopped);
                    return stopped;
                }

                foreach (var turnEvent in Translate(line, interrupted))
                {
                    events.TryWrite(turnEvent);
                    if (turnEvent is TurnEnded ended)
                    {
                        return ended;
                    }
                }
            }
        }
        finally
        {
            deadline?.Dispose();
        }
    }

    internal IReadOnlyList<HistoryEvent> Translate(string line, bool interrupted)
    {
        JsonObject? json;
        try
        {
            json = JsonNode.Parse(line) as JsonObject;
        }
        catch (JsonException)
        {
            return [];
        }

        // Lines from a subagent carry the ID of the Tool call that started it; the main conversation's carry null.
        if (json is null || Text(json["parent_tool_use_id"]) is not null)
        {
            return [];
        }

        var now = time.GetUtcNow();
        return Text(json["type"]) switch
        {
            "assistant" => AssistantEvents(json, now),
            "user" => UserEvents(json, now),
            "result" => ResultEvents(json, interrupted, now),
            _ => [],
        };
    }

    // The Tool call's summary: its first known field, on one line and cut to 80 characters.
    internal static string Summary(JsonNode? input)
    {
        if (input is not JsonObject fields)
        {
            return string.Empty;
        }

        foreach (var field in SummaryFields)
        {
            if (Text(fields[field]) is { } value && !string.IsNullOrWhiteSpace(value))
            {
                var oneLine = value.ReplaceLineEndings(" ").Trim();
                return oneLine.Length > 80 ? oneLine[..79] + "…" : oneLine;
            }
        }

        return string.Empty;
    }

    internal static IReadOnlyList<string> Arguments(IReadOnlyList<string> permissionArguments, string id, bool resume) =>
    [
        "-p", "--verbose", "--input-format", "stream-json", "--output-format", "stream-json", "--permission-prompts", "none",
        .. permissionArguments,
        resume ? "--resume" : "--session-id",
        id,
    ];

    private async Task RunTurnAsync(string text, ChannelWriter<HistoryEvent> events, CancellationToken cancellationToken)
    {
        try
        {
            if (cancellationToken.IsCancellationRequested)
            {
                events.TryWrite(new TurnEnded(time.GetUtcNow(), TurnOutcome.Interrupted, null));
                return;
            }

            ProviderProcess process;
            try
            {
                process = RunningProcess();
            }
            catch (ObjectDisposedException)
            {
                events.TryWrite(new TurnEnded(time.GetUtcNow(), TurnOutcome.Interrupted, null));
                return;
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
            {
                logger.LogWarning(exception, "Could not start Claude Code in {Directory}", directory);
                events.TryWrite(new TurnEnded(time.GetUtcNow(), TurnOutcome.Failed, $"Could not start Claude Code: {exception.Message}"));
                return;
            }

            process.DiscardWaitingLines();
            await process.WriteLineAsync(UserLine(text)).ConfigureAwait(false);
            var ended = await ReadTurnAsync(process.Lines, process.WriteLineAsync, () => StopProcess(process), events, cancellationToken).ConfigureAwait(false);
            if (ended is null)
            {
                StopProcess(process);
                var error = process.LastErrorLine is null
                    ? "Claude Code stopped unexpectedly."
                    : $"Claude Code stopped unexpectedly: {process.LastErrorLine}";
                events.TryWrite(cancellationToken.IsCancellationRequested
                    ? new TurnEnded(time.GetUtcNow(), TurnOutcome.Interrupted, null)
                    : new TurnEnded(time.GetUtcNow(), TurnOutcome.Failed, error));
            }
            else if (ended.Outcome == TurnOutcome.Failed)
            {
                // The spec wants a fresh process for the next Turn, which resumes the Conversation.
                StopProcess(process);
            }
        }
        finally
        {
            events.TryComplete();
        }
    }

    private ProviderProcess RunningProcess()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_process is { } running && !running.HasExited)
            {
                return running;
            }

            _process?.Dispose();
            _process = ProviderProcess.Start(executable, Arguments(permission.Arguments, Id!, _resume), directory, logger);
            logger.LogInformation("Started Claude Code for conversation {Id} in {Directory}", Id, directory);
            _resume = true;
            return _process;
        }
    }

    private void StopProcess(ProviderProcess process)
    {
        lock (_gate)
        {
            if (_process == process)
            {
                _process = null;
            }
        }

        process.Dispose();
    }

    private IReadOnlyList<HistoryEvent> ResultEvents(JsonObject result, bool interrupted, DateTimeOffset now)
    {
        if (Text(result["startup_failure_reason"]) == "resume_target_not_found")
        {
            CanResume = false;
            logger.LogInformation("Conversation {ConversationId} can't be resumed", Id);
        }

        // The interrupt makes Claude Code report an error in the result, so an interrupted Turn ends as Interrupted and that error isn't shown.
        if (interrupted)
        {
            return [new TurnEnded(now, TurnOutcome.Interrupted, null)];
        }

        if (Flag(result["is_error"]) is true || Text(result["subtype"])?.StartsWith("error", StringComparison.Ordinal) == true)
        {
            return [new TurnEnded(now, TurnOutcome.Failed, ErrorText(result))];
        }

        return [new TurnEnded(now, TurnOutcome.Completed, null)];
    }

    private static IReadOnlyList<HistoryEvent> AssistantEvents(JsonObject assistant, DateTimeOffset now)
    {
        // An API error repeats the error that the result line carries, so only the result shows it.
        if (Flag(assistant["is_api_error_message"]) is true)
        {
            return [];
        }

        var events = new List<HistoryEvent>();
        foreach (var block in ContentBlocks(assistant))
        {
            var type = Text(block["type"]);
            if (type == "text" && Text(block["text"]) is { } text && !string.IsNullOrWhiteSpace(text))
            {
                events.Add(new AgentAnswered(now, text));
            }
            else if (type == "tool_use" && Text(block["id"]) is { } id && Text(block["name"]) is { } name)
            {
                events.Add(new ToolCallStarted(now, id, name, Summary(block["input"])));
            }
        }

        return events;
    }

    private static IReadOnlyList<HistoryEvent> UserEvents(JsonObject user, DateTimeOffset now)
    {
        var events = new List<HistoryEvent>();
        foreach (var block in ContentBlocks(user))
        {
            if (Text(block["type"]) == "tool_result" && Text(block["tool_use_id"]) is { } id)
            {
                // A missing is_error means the Tool call succeeded.
                events.Add(new ToolCallFinished(now, id, Flag(block["is_error"]) is not true));
            }
        }

        return events;
    }

    // The error shown for a failed Turn: the result text, else the errors joined, else the subtype.
    private static string ErrorText(JsonObject result)
    {
        if (Text(result["result"]) is { } text && !string.IsNullOrWhiteSpace(text))
        {
            return text;
        }

        var errors = new List<string>();
        if (result["errors"] is JsonArray array)
        {
            foreach (var error in array)
            {
                if (Text(error) is { } message && !string.IsNullOrWhiteSpace(message))
                {
                    errors.Add(message);
                }
            }
        }

        if (errors.Count > 0)
        {
            return string.Join("; ", errors);
        }

        return Text(result["subtype"]) is { } subtype && !string.IsNullOrWhiteSpace(subtype) ? subtype : "Claude Code reported an error.";
    }

    // The blocks of a line's message content. A content that is a plain string has none.
    private static IEnumerable<JsonObject> ContentBlocks(JsonObject line) =>
        ((line["message"] as JsonObject)?["content"] as JsonArray)?.OfType<JsonObject>() ?? [];

    // Missing fields and fields of another JSON kind read as null, so a line Claude Code shapes differently never throws.
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static bool? Flag(JsonNode? node) => node is JsonValue value && value.TryGetValue(out bool flag) ? flag : null;

    private static string UserLine(string text) => new JsonObject
    {
        ["type"] = "user",
        ["message"] = new JsonObject { ["role"] = "user", ["content"] = text },
    }.ToJsonString();

    private static string InterruptLine() => new JsonObject
    {
        ["type"] = "control_request",
        ["request_id"] = Guid.NewGuid().ToString(),
        ["request"] = new JsonObject { ["subtype"] = "interrupt" },
    }.ToJsonString();
}
