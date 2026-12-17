using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Sancho.History;

namespace Sancho.Providers;

// One cursor-agent -p process per Turn: the Turn's text goes on the command line, and each Turn after the first resumes the Conversation.
internal sealed class CursorAgentConversation(
    ProviderLaunch launch, string directory, PermissionOption permission, string? conversationId, TimeProvider time, ILogger logger) : IConversation
{
    // Cursor Agent writes its result before it saves the Conversation, so it gets this long to exit by itself before it is killed.
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(5);

    // The fields a Tool call's summary is taken from, in the order they're tried: a grep's pattern says more than its folder.
    private static readonly string[] SummaryFields =
    [
        "command", "pattern", "globPattern", "query", "searchTerm", "url", "path", "description",
    ];

    private const string ToolCallSuffix = "ToolCall";

    private readonly Lock _gate = new();
    private ProviderProcess? _process;          // guarded by _gate
    private bool _disposed;                     // guarded by _gate
    private volatile string? _id = conversationId;

    // Null for a new Conversation until Cursor Agent names it in the first Turn's system line.
    public string? Id => _id;

    // Cursor Agent opens an empty Conversation for an ID it doesn't know instead of refusing it, so Sancho can't tell that a resume failed.
    public bool CanResume => true;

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

    internal static IReadOnlyList<string> Arguments(
        IReadOnlyList<string> permissionArguments, string directory, string? conversationId, string text) =>
    [
        "-p", "--output-format", "stream-json", "--workspace", directory,
        // Print mode refuses a folder that Cursor Agent hasn't been told to trust, and choosing the Agent's folder is that decision.
        "--trust",
        .. conversationId is null ? Array.Empty<string>() : ["--resume", conversationId],
        .. permissionArguments,
        text,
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

            var arguments = Arguments(permission.Arguments, directory, _id, text);
            var length = launch.CommandLineLength(arguments);
            if (length > ProviderLaunch.MaxCommandLineLength)
            {
                logger.LogWarning("Cursor Agent's command line in {Directory} would be {Length} characters", directory, length);
                events.TryWrite(new TurnEnded(
                    time.GetUtcNow(),
                    TurnOutcome.Failed,
                    string.Create(CultureInfo.InvariantCulture, $"This turn is too long for Cursor Agent: its command line would be {length:N0} characters, and Windows allows {ProviderLaunch.MaxCommandLineLength:N0}.")));
                return;
            }

            ProviderProcess process;
            try
            {
                process = StartProcess(arguments);
            }
            catch (ObjectDisposedException)
            {
                events.TryWrite(new TurnEnded(time.GetUtcNow(), TurnOutcome.Interrupted, null));
                return;
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
            {
                logger.LogWarning(exception, "Could not start Cursor Agent in {Directory}", directory);
                events.TryWrite(new TurnEnded(time.GetUtcNow(), TurnOutcome.Failed, $"Could not start Cursor Agent: {exception.Message}"));
                return;
            }

            try
            {
                // Print mode takes the Turn's text as an argument and reads nothing from stdin.
                process.CloseInput();
                var ended = await ReadTurnAsync(
                    process.Lines, () => process.LastErrorLine, () => StopProcess(process), events, Guid.NewGuid().ToString("N"), cancellationToken)
                    .ConfigureAwait(false);
                if (ended.Outcome != TurnOutcome.Interrupted)
                {
                    await WaitForExitAsync(process, cancellationToken).ConfigureAwait(false);
                }
            }
            finally
            {
                StopProcess(process);
            }
        }
        finally
        {
            events.TryComplete();
        }
    }

    private ProviderProcess StartProcess(IReadOnlyList<string> arguments)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _process = launch.Start(arguments, directory, logger);
            logger.LogInformation("Started Cursor Agent for conversation {Id} in {Directory}", _id ?? "(new)", directory);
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

    // Waits for Cursor Agent to exit by itself and its output to end, for at most ExitTimeout, or until the Turn is stopped.
    private async Task WaitForExitAsync(ProviderProcess process, CancellationToken cancellationToken)
    {
        using var timeout = new CancellationTokenSource(ExitTimeout, time);
        using var waiting = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token);
        try
        {
            await foreach (var _ in process.Lines.ReadAllAsync(waiting.Token).ConfigureAwait(false))
            {
            }
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            logger.LogWarning("Cursor Agent was still running {Timeout} after its turn ended", ExitTimeout);
        }
        catch (OperationCanceledException)
        {
            // The Turn was stopped, so StopProcess kills Cursor Agent now.
        }
    }

    // Returns the Turn's TurnEnded after writing it to events.
    internal async Task<TurnEnded> ReadTurnAsync(
        ChannelReader<string> lines, Func<string?> lastErrorLine, Action kill, ChannelWriter<HistoryEvent> events, string turnId,
        CancellationToken cancellationToken)
    {
        var turn = new TurnState(turnId);
        while (true)
        {
            string line;
            try
            {
                line = await lines.ReadAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (ChannelClosedException)
            {
                return End(turn, cancellationToken.IsCancellationRequested
                    ? new TurnEnded(time.GetUtcNow(), TurnOutcome.Interrupted, null)
                    : new TurnEnded(time.GetUtcNow(), TurnOutcome.Failed, StoppedError(lastErrorLine())), events);
            }
            catch (OperationCanceledException)
            {
                kill();
                return End(turn, new TurnEnded(time.GetUtcNow(), TurnOutcome.Interrupted, null), events);
            }

            foreach (var turnEvent in Translate(line, turn))
            {
                if (turnEvent is TurnEnded ended)
                {
                    return End(turn, ended, events);
                }

                events.TryWrite(turnEvent);
            }
        }
    }

    // A Tool call the Turn ended without finishing, such as a command still running when Cursor Agent was killed, finishes as failed.
    private static TurnEnded End(TurnState turn, TurnEnded ended, ChannelWriter<HistoryEvent> events)
    {
        foreach (var id in turn.Running)
        {
            events.TryWrite(new ToolCallFinished(ended.Timestamp, id, false));
        }

        turn.Running.Clear();
        events.TryWrite(ended);
        return ended;
    }

    // A Turn that fails writes no result: Cursor Agent writes its error to stderr and exits, so its last stderr line says why.
    private static string StoppedError(string? errorLine) =>
        errorLine is null ? "Cursor Agent stopped unexpectedly." : $"Cursor Agent stopped unexpectedly: {errorLine}";

    private IReadOnlyList<HistoryEvent> Translate(string line, TurnState turn)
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

        if (json is null)
        {
            return [];
        }

        var now = time.GetUtcNow();
        switch (Text(json["type"]))
        {
            case "system" when Text(json["session_id"]) is { } id && !string.IsNullOrWhiteSpace(id):
                _id = id;
                return [];
            case "assistant":
                return AssistantEvents(json, now);
            case "tool_call" when json["tool_call"] is JsonObject toolCall:
                return ToolCallEvents(json, toolCall, turn, now);
            case "result":
                return ResultEvents(json, now);
            default:
                return [];
        }
    }

    // Each assistant line holds the text since the previous Tool call, not a delta, so each text block is one answer.
    private static IReadOnlyList<HistoryEvent> AssistantEvents(JsonObject assistant, DateTimeOffset now)
    {
        var events = new List<HistoryEvent>();
        foreach (var block in Objects((assistant["message"] as JsonObject)?["content"]))
        {
            if (Text(block["type"]) == "text" && NotBlank(Text(block["text"])) is { } text)
            {
                events.Add(new AgentAnswered(now, text));
            }
        }

        return events;
    }

    // The tool is the one property of tool_call whose value is an object, such as shellToolCall.
    private static IReadOnlyList<HistoryEvent> ToolCallEvents(JsonObject line, JsonObject toolCall, TurnState turn, DateTimeOffset now)
    {
        var callId = NotBlank(Text(line["call_id"]));
        var tool = toolCall.FirstOrDefault(property => property.Value is JsonObject);
        if (callId is null || tool.Value is not JsonObject detail)
        {
            return [];
        }

        // Cursor Agent's call IDs come from the model's stream, so they needn't be unique across processes. The Turn's ID comes
        // first, as Codex's Tool call IDs do.
        var id = turn.ToolCallId(callId);
        var key = tool.Key;
        var subtype = Text(line["subtype"]);
        if (subtype == "started")
        {
            if (!turn.Started.Add(id))
            {
                return [];
            }

            turn.Running.Add(id);
            return [new ToolCallStarted(now, id, ToolName(key), Summary(key, detail))];
        }

        if (subtype != "completed")
        {
            return [];
        }

        var events = new List<HistoryEvent>();

        // Some Tool calls arrive completed without having started.
        if (turn.Started.Add(id))
        {
            events.Add(new ToolCallStarted(now, id, ToolName(key), Summary(key, detail)));
        }
        else if (!turn.Running.Contains(id))
        {
            return [];
        }

        turn.Running.Remove(id);
        events.Add(new ToolCallFinished(now, id, Succeeded(detail)));
        return events;
    }

    // The result's text repeats the answers, so only a failed Turn shows it.
    private static IReadOnlyList<HistoryEvent> ResultEvents(JsonObject result, DateTimeOffset now)
    {
        if (Flag(result["is_error"]) is true || (Text(result["subtype"]) is { } subtype && subtype != "success"))
        {
            return [new TurnEnded(now, TurnOutcome.Failed, ErrorText(result))];
        }

        return [new TurnEnded(now, TurnOutcome.Completed, null)];
    }

    // The error shown for a failed Turn: the result's text, else its error, else a general one.
    private static string ErrorText(JsonObject result) =>
        NotBlank(Text(result["result"])) ?? NotBlank(Text(result["error"])) ?? "Cursor Agent reported an error.";

    // The name a Tool call shows, from its key: readToolCall is Read, and webSearchToolCall is WebSearch.
    internal static string ToolName(string key)
    {
        var name = key.Length > ToolCallSuffix.Length && key.EndsWith(ToolCallSuffix, StringComparison.Ordinal)
            ? key[..^ToolCallSuffix.Length]
            : key;
        return name switch
        {
            "ls" => "List",
            "mcp" => "MCP",
            "" => "Tool",
            _ => char.ToUpperInvariant(name[0]) + name[1..],
        };
    }

    // An MCP Tool call shows its server and tool; any other shows the first of its arguments that has text, on one line.
    internal static string Summary(string key, JsonObject detail)
    {
        if (detail["args"] is not JsonObject args)
        {
            return string.Empty;
        }

        if (key == "mcpToolCall")
        {
            return ToolCallSummary.OneLine(
                string.Join(".", new[] { NotBlank(Text(args["providerIdentifier"])), NotBlank(Text(args["toolName"])) }.OfType<string>()));
        }

        foreach (var field in SummaryFields)
        {
            if (NotBlank(Text(args[field])) is { } value)
            {
                return ToolCallSummary.OneLine(value);
            }
        }

        return string.Empty;
    }

    // The result holds success, or another outcome such as error, failure (a non-zero exit code) or rejected. A Tool call that completed
    // without a result counts as succeeded.
    private static bool Succeeded(JsonObject detail) => detail["result"] is not JsonObject result || result["success"] is not null;

    private static string? NotBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    private static IEnumerable<JsonObject> Objects(JsonNode? node) => (node as JsonArray)?.OfType<JsonObject>() ?? [];

    // Missing fields and fields of another JSON kind read as null, so a line Cursor Agent shapes differently never throws.
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    private static bool? Flag(JsonNode? node) => node is JsonValue value && value.TryGetValue(out bool flag) ? flag : null;

    // What one Turn has seen of Cursor Agent's Tool calls.
    private sealed class TurnState(string turnId)
    {
        public HashSet<string> Started { get; } = [];

        // Tool calls that started and haven't finished, in the order they started.
        public List<string> Running { get; } = [];

        public string ToolCallId(string callId) => $"{turnId}:{callId}";
    }
}
