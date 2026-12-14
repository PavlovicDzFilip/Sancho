using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Sancho.Console.Agents;

internal sealed class CodexAgentService : IAgent
{
    private const string Executable = "codex";


    private readonly string? _resumeSessionId;
    private readonly ILogger<CodexAgentService> _logger;
    private readonly Channel<string> _input = Channel.CreateUnbounded<string>();

    private string? _sessionId;
    private int _ready;
    private CancellationTokenSource? _activeTurn;
    private readonly AgentLaunchOptions _launchOptions;

    public CodexAgentService(string? resumeSessionId, ILogger<CodexAgentService> logger,
        AgentLaunchOptions? launchOptions = null)
    {
        _resumeSessionId = resumeSessionId;
        _sessionId = resumeSessionId;
        _logger = logger;
        _launchOptions = launchOptions ?? new AgentLaunchOptions();
    }

    public string? SessionId => Volatile.Read(ref _sessionId);


    public bool Interrupt()
    {
        var turn = Volatile.Read(ref _activeTurn);
        if (turn is null)
            return false;
        try
        {
            _ = turn.CancelAsync().ContinueWith(
                task => _logger.LogWarning(task.Exception, "Interrupting the in-flight codex turn failed"),
                TaskContinuationOptions.OnlyOnFaulted);
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not interrupt the in-flight codex turn");
            return false;
        }
    }


    public void Send(string sentence)
    {
        if (Interlocked.CompareExchange(ref _ready, 0, 1) != 1)
            throw new InvalidOperationException($"{Executable} is not ready to accept input.");
        if (!_input.Writer.TryWrite(sentence))
            throw new InvalidOperationException("Agent event stream has stopped.");
    }


    public async IAsyncEnumerable<AgentEvent> RunAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        var events = Channel.CreateUnbounded<AgentEvent>();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var worker = WorkerAsync(events.Writer, lifetime.Token);

        try
        {
            await foreach (var evt in events.Reader.ReadAllAsync(lifetime.Token))
                yield return evt;
        }
        finally
        {
            await lifetime.CancelAsync();
            await worker;
        }
    }


    private async Task WorkerAsync(ChannelWriter<AgentEvent> writer, CancellationToken ct)
    {
        var turnActive = false;
        try
        {
            Interlocked.Exchange(ref _ready, 1);
            writer.TryWrite(AgentEvent.Ready.Instance);

            await foreach (var sentence in _input.Reader.ReadAllAsync(ct))
            {
                Interlocked.Exchange(ref _ready, 0);
                turnActive = true;
                var turnCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                Interlocked.Exchange(ref _activeTurn, turnCts);
                var interrupted = false;
                try
                {
                    writer.TryWrite(AgentEvent.TurnStart.Instance);
                    await RunTurnAsync(writer, sentence, turnCts.Token);
                    writer.TryWrite(AgentEvent.TurnComplete.Instance);
                    turnActive = false;
                }
                catch (OperationCanceledException) when (turnCts.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    interrupted = true;
                    turnActive = false;
                }
                finally
                {
                    Interlocked.Exchange(ref _activeTurn, null);
                    turnCts.Dispose();
                }

                if (interrupted) writer.TryWrite(AgentEvent.TurnInterrupted.Instance);
                Interlocked.Exchange(ref _ready, 1);
                writer.TryWrite(AgentEvent.Ready.Instance);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            writer.TryWrite(new AgentEvent.Error($"{Executable} failed: {ex.Message}"));
            if (turnActive)
                writer.TryWrite(AgentEvent.TurnComplete.Instance);
        }
        finally
        {
            Interlocked.Exchange(ref _activeTurn, null);
            Interlocked.Exchange(ref _ready, 0);
            _input.Writer.TryComplete();
            writer.TryComplete();
        }
    }

    private async Task RunTurnAsync(ChannelWriter<AgentEvent> writer, string sentence, CancellationToken ct)
    {
        var psi = CodexCli.CreateStartInfo(_launchOptions, []);
        psi.ArgumentList.Add("exec");

        _launchOptions.AppendAgentArguments(psi, PermissionArguments());
        if (_sessionId is not null)
        {
            psi.ArgumentList.Add("resume");
            psi.ArgumentList.Add(_sessionId);
        }

        psi.ArgumentList.Add("--json");
        var instructions = _launchOptions.ReadInstructions();
        if (instructions.Length > 0)
        {
            psi.ArgumentList.Add("-c");
            psi.ArgumentList.Add("developer_instructions=" + JsonSerializer.Serialize(instructions));
        }

        psi.ArgumentList.Add("-");
        var emitted = new HashSet<string>();
        var started = new HashSet<string>();
        var terminalReceived = false;

        await using var owned = OwnedAgentProcess.Start(psi, ct);
        var process = owned.Process;
        var inputTask = WriteInputAsync(process, sentence, ct);
        _logger.LogDebug("→ {Executable}: {Text}", Executable, sentence);

        var stderrTask = ReadStderrAsync(process, writer, ct);
        try
        {
            using var reader = new StreamReader(process.StandardOutput.BaseStream, Encoding.UTF8);
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                _logger.LogDebug("← {Executable}: {Line}", Executable, line);
                try
                {
                    using var doc = JsonDocument.Parse(line);
                    HandleEvent(doc.RootElement, writer, emitted, started);
                    terminalReceived |= String(doc.RootElement, "type") is "turn.completed" or "turn.failed";
                }
                catch (JsonException)
                {
                    writer.TryWrite(new AgentEvent.Status(line, AgentStatusKind.Info));
                }
            }

            await inputTask;
            await process.WaitForExitAsync(ct);
            await stderrTask;


            ct.ThrowIfCancellationRequested();
            if (_sessionId is null)
                throw new InvalidOperationException(
                    "Codex did not provide a thread ID; refusing to start an unrelated conversation.");

            if (process.ExitCode == 0 && !terminalReceived)
                throw new InvalidOperationException("Codex exited without a terminal turn event.");
            if (process.ExitCode != 0)
                writer.TryWrite(new AgentEvent.Error($"{Executable} exited with code {process.ExitCode}"));
        }
        finally
        {
            await owned.StopAsync();
            await stderrTask;
            try
            {
                await inputTask;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
            {
            }
        }
    }

    private string[] PermissionArguments()
        => _launchOptions.PermissionMode switch
        {
            null or "default" => Array.Empty<string>(),
            "read-only" => ["--sandbox", "read-only", "--ask-for-approval", "on-request"],
            "workspace-write" => ["--sandbox", "workspace-write", "--ask-for-approval", "on-request"],
            "full-access" => ["--sandbox", "danger-full-access", "--ask-for-approval", "never"],
            var mode => throw new InvalidOperationException($"Unsupported Codex permission mode '{mode}'.")
        };

    private static async Task WriteInputAsync(Process process, string sentence, CancellationToken ct)
    {
        try
        {
            await process.StandardInput.WriteAsync(sentence.AsMemory(), ct);
        }
        finally
        {
            process.StandardInput.Close();
        }
    }

    private static async Task ReadStderrAsync(Process process, ChannelWriter<AgentEvent> writer, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(process.StandardError.BaseStream, Encoding.UTF8);
            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                    writer.TryWrite(new AgentEvent.Status(line, AgentStatusKind.Stderr));
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException)
        {
        }
    }

    private static string? String(JsonElement element, string property) =>
        element.ValueKind == JsonValueKind.Object && element.TryGetProperty(property, out var value)
                                                  && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private void HandleEvent(JsonElement root, ChannelWriter<AgentEvent> writer, HashSet<string> emitted,
        HashSet<string> started)
    {
        var type = String(root, "type");
        if (type == "thread.started")
        {
            if (String(root, "thread_id") is { Length: > 0 } threadId)
            {
                if (_sessionId is not null && _sessionId != threadId)
                    throw new InvalidOperationException("Codex resumed a different thread than requested.");
                _sessionId = threadId;
            }

            return;
        }

        if (type is "error" or "turn.failed")
        {
            var message = String(root, "message");
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("error", out var error))
                message ??= String(error, "message");
            writer.TryWrite(new AgentEvent.Error(message ?? "Codex turn failed."));
            return;
        }

        if (type is not ("item.started" or "item.updated" or "item.completed")
            || !root.TryGetProperty("item", out var item) || item.ValueKind != JsonValueKind.Object) return;
        var itemType = String(item, "type");
        var id = String(item, "id") ?? item.GetRawText();
        if (itemType == "agent_message")
        {
            if (type == "item.completed" && emitted.Add(id) && String(item, "text") is { Length: > 0 } text)
                writer.TryWrite(new AgentEvent.AssistantText(text));
            return;
        }

        if (itemType == "error")
        {
            if (type == "item.completed" && emitted.Add(id))
                writer.TryWrite(new AgentEvent.Error(String(item, "message") ?? "Codex item failed."));
            return;
        }

        if (itemType is not ("command_execution" or "file_change" or "mcp_tool_call" or "web_search")) return;
        if (started.Add(id))
            writer.TryWrite(new AgentEvent.ToolUse(itemType,
                String(item, "command") ?? String(item, "tool") ?? String(item, "query") ?? item.GetRawText()));
        if (type == "item.completed" && emitted.Add(id))
        {
            var failed = String(item, "status") == "failed"
                         || (item.TryGetProperty("exit_code", out var exit) && exit.ValueKind == JsonValueKind.Number &&
                             exit.TryGetInt32(out var code) && code != 0)
                         || (item.TryGetProperty("error", out var error) &&
                             error.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined));
            writer.TryWrite(new AgentEvent.ToolResult(id, failed));
        }
    }
}