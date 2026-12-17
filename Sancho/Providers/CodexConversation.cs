using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Sancho.History;

namespace Sancho.Providers;

// One codex exec process per Turn: the first Turn starts the Conversation, and each later one resumes it.
internal sealed partial class CodexConversation(
    ProviderLaunch launch, string directory, PermissionOption permission, string? conversationId, TimeProvider time, ILogger logger) : IConversation
{
    // Codex exits by itself within about a second of its Turn ending, and may still be writing the Conversation until then, so it gets
    // this long before it is killed.
    private static readonly TimeSpan ExitTimeout = TimeSpan.FromSeconds(5);

    private readonly Lock _gate = new();
    private ProviderProcess? _process;          // guarded by _gate
    private bool _disposed;                     // guarded by _gate
    private volatile string? _id = conversationId;

    // Null for a new Conversation until Codex names it in the first Turn's thread.started.
    public string? Id => _id;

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

    internal static IReadOnlyList<string> Arguments(IReadOnlyList<string> permissionArguments, string? conversationId) =>
        conversationId is null
            ? ["exec", "--json", "--skip-git-repo-check", .. permissionArguments, "-"]
            // codex exec resume has no --sandbox option, so the permission flag goes before resume.
            : ["exec", .. permissionArguments, "resume", conversationId, "--json", "--skip-git-repo-check", "-"];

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
                process = StartProcess();
            }
            catch (ObjectDisposedException)
            {
                events.TryWrite(new TurnEnded(time.GetUtcNow(), TurnOutcome.Interrupted, null));
                return;
            }
            catch (Exception exception) when (exception is Win32Exception or InvalidOperationException)
            {
                logger.LogWarning(exception, "Could not start Codex in {Directory}", directory);
                events.TryWrite(new TurnEnded(time.GetUtcNow(), TurnOutcome.Failed, $"Could not start Codex: {exception.Message}"));
                return;
            }

            try
            {
                await process.WriteLineAsync(text).ConfigureAwait(false);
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

    private ProviderProcess StartProcess()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _process = launch.Start(Arguments(permission.Arguments, _id), directory, logger);
            logger.LogInformation("Started Codex for conversation {Id} in {Directory}", _id ?? "(new)", directory);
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

    // Waits for Codex to exit by itself and its output to end, for at most ExitTimeout, or until the Turn is stopped.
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
            logger.LogWarning("Codex was still running {Timeout} after its turn ended", ExitTimeout);
        }
        catch (OperationCanceledException)
        {
            // The Turn was stopped, so StopProcess kills Codex now.
        }
    }

    // Returns the Turn's TurnEnded after writing it to events. Codex numbers its items from item_0 in every process, so Tool call IDs
    // start with turnId to stay unique in History.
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
                    : new TurnEnded(time.GetUtcNow(), TurnOutcome.Failed, StoppedError(turn, lastErrorLine())), events);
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

    // A Tool call the Turn ended without finishing, such as a command still running when Codex was killed, finishes as failed.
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

    // Why a Turn whose output ended without turn.completed or turn.failed failed.
    private string StoppedError(TurnState turn, string? errorLine)
    {
        if (errorLine is not null && errorLine.Contains("no rollout found", StringComparison.OrdinalIgnoreCase))
        {
            CanResume = false;
            logger.LogInformation("Conversation {ConversationId} can't be resumed", _id);
            return $"Codex can't resume this conversation: {errorLine}";
        }

        return turn.Error ?? (errorLine is null ? "Codex stopped unexpectedly." : $"Codex stopped unexpectedly: {errorLine}");
    }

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
            case "thread.started" when Text(json["thread_id"]) is { } id && !string.IsNullOrWhiteSpace(id):
                _id = id;
                return [];
            case "item.started" when json["item"] is JsonObject started:
                return ItemStarted(started, turn, now);
            case "item.completed" when json["item"] is JsonObject completed:
                return ItemCompleted(completed, turn, now);
            case "turn.completed":
                return [new TurnEnded(now, TurnOutcome.Completed, null)];
            case "turn.failed":
                return [new TurnEnded(now, TurnOutcome.Failed, FailureMessage(json, turn))];
            case "error" when Text(json["message"]) is { } message && !string.IsNullOrWhiteSpace(message):
                // Codex reports retries as errors too and can still complete the Turn, so an error fails the Turn only if it ends without completing.
                logger.LogWarning("Codex reported an error: {Message}", message);
                turn.Error = message;
                return [];
            default:
                return [];
        }
    }

    private static IReadOnlyList<HistoryEvent> ItemStarted(JsonObject item, TurnState turn, DateTimeOffset now)
    {
        if (ToolName(Text(item["type"])) is not { } tool || Text(item["id"]) is not { } itemId)
        {
            return [];
        }

        var id = turn.ToolCallId(itemId);
        if (!turn.Started.Add(id))
        {
            return [];
        }

        turn.Running.Add(id);
        return [new ToolCallStarted(now, id, tool, Summary(item))];
    }

    private IReadOnlyList<HistoryEvent> ItemCompleted(JsonObject item, TurnState turn, DateTimeOffset now)
    {
        if (Text(item["id"]) is not { } itemId)
        {
            return [];
        }

        var type = Text(item["type"]);
        if (type == "agent_message")
        {
            if (turn.Answered.Add(itemId) && Text(item["text"]) is { } text && !string.IsNullOrWhiteSpace(text))
            {
                return [new AgentAnswered(now, text)];
            }

            return [];
        }

        if (ToolName(type) is { } tool)
        {
            var id = turn.ToolCallId(itemId);
            var events = new List<HistoryEvent>();

            // Some Tool calls, such as file changes, arrive completed without having started.
            if (turn.Started.Add(id))
            {
                events.Add(new ToolCallStarted(now, id, tool, Summary(item)));
            }
            else if (!turn.Running.Contains(id))
            {
                return [];
            }

            turn.Running.Remove(id);
            events.Add(new ToolCallFinished(now, id, Succeeded(item)));
            return events;
        }

        if (type == "error" && Text(item["message"]) is { } message && !string.IsNullOrWhiteSpace(message))
        {
            logger.LogWarning("Codex warned: {Message}", message);
        }

        return [];
    }

    private static string FailureMessage(JsonObject turnFailed, TurnState turn) =>
        Text((turnFailed["error"] as JsonObject)?["message"]) is { } message && !string.IsNullOrWhiteSpace(message)
            ? message
            : turn.Error ?? "Codex reported an error.";

    private static string? ToolName(string? itemType) => itemType switch
    {
        "command_execution" => "Shell",
        "file_change" => "Edit",
        "mcp_tool_call" => "MCP",
        "web_search" => "WebSearch",
        _ => null,
    };

    // Codex can close an unfinished item as completed with its status still in_progress, so only a completed status counts.
    private static bool Succeeded(JsonObject item) =>
        Text(item["status"]) is null or "completed"
        && (item["exit_code"] is not JsonValue exitCode || !exitCode.TryGetValue(out int code) || code == 0)
        && item["error"] is not JsonObject;

    internal static string Summary(JsonObject item)
    {
        var action = item["action"] as JsonObject;
        var summary = Text(item["type"]) switch
        {
            "command_execution" => Command(Text(item["command"]) ?? string.Empty),
            "file_change" => string.Join(", ", Objects(item["changes"]).Select(change => Text(change["path"])).OfType<string>()),
            "mcp_tool_call" => string.Join(".", new[] { NotBlank(Text(item["server"])), NotBlank(Text(item["tool"])) }.OfType<string>()),
            "web_search" => NotBlank(Text(item["query"])) ?? NotBlank(Text(action?["query"])) ?? Text(action?["url"]) ?? string.Empty,
            _ => string.Empty,
        };

        return ToolCallSummary.OneLine(summary);
    }

    // Codex runs each command through a shell, as in "C:\\…\\powershell.exe" -Command 'Get-ChildItem', so the summary is the command inside.
    internal static string Command(string command)
    {
        var match = ShellCommand().Match(command);
        if (!match.Success)
        {
            return command;
        }

        var inner = match.Groups["command"].Value.Trim();
        if (inner.Length >= 2 && inner[0] == '\'' && inner[^1] == '\'')
        {
            // Inside single quotes, PowerShell doubles a quote.
            return inner[1..^1].Replace("''", "'");
        }

        return inner.Length >= 2 && inner[0] == '"' && inner[^1] == '"' ? inner[1..^1] : inner;
    }

    [GeneratedRegex("""^\s*"?(?:[^"]*[\\/])?(?:powershell|pwsh|bash|zsh|sh)(?:\.exe)?"?\s+(?:.*?\s)?-(?:Command|c|lc)\s+(?<command>.+)$""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ShellCommand();

    private static IEnumerable<JsonObject> Objects(JsonNode? node) => (node as JsonArray)?.OfType<JsonObject>() ?? [];

    private static string? NotBlank(string? text) => string.IsNullOrWhiteSpace(text) ? null : text;

    // Missing fields and fields of another JSON kind read as null, so a line Codex shapes differently never throws.
    private static string? Text(JsonNode? node) => node is JsonValue value && value.TryGetValue(out string? text) ? text : null;

    // What one Turn has seen of Codex's items.
    private sealed class TurnState(string turnId)
    {
        public HashSet<string> Started { get; } = [];

        // Tool calls that started and haven't finished, in the order they started.
        public List<string> Running { get; } = [];

        public HashSet<string> Answered { get; } = [];

        // The message of the last error event.
        public string? Error { get; set; }

        public string ToolCallId(string itemId) => $"{turnId}:{itemId}";
    }
}
