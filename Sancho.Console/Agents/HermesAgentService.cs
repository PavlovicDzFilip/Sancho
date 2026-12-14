using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Sancho.Console.Agents;

internal sealed class HermesAgentService : IAgent
{
    private const string Executable = "hermes";

    private readonly string? _resumeSessionId;
    private readonly ILogger<HermesAgentService> _logger;
    private readonly AgentLaunchOptions _launchOptions;
    private readonly Channel<string> _input = Channel.CreateUnbounded<string>();
    private string? _sessionId;
    private int _ready;
    private CancellationTokenSource? _activeTurn;

    public HermesAgentService(string? resumeSessionId, ILogger<HermesAgentService> logger,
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
                task => _logger.LogWarning(task.Exception, "Interrupting the in-flight hermes turn failed"),
                TaskContinuationOptions.OnlyOnFaulted);
            return true;
        }
        catch (ObjectDisposedException)
        {
            return false;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not interrupt the in-flight hermes turn");
            return false;
        }
    }

    public void Send(string sentence)
    {
        if (Interlocked.CompareExchange(ref _ready, 0, 1) != 1)
            throw new InvalidOperationException("hermes is not ready to accept input.");
        if (!_input.Writer.TryWrite(sentence))
            throw new InvalidOperationException("Agent event stream has stopped.");
    }

    public async IAsyncEnumerable<AgentEvent> RunAsync([EnumeratorCancellation] CancellationToken ct = default)
    {
        var events = Channel.CreateUnbounded<AgentEvent>();
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var worker = WorkerAsync(events.Writer, lifetime.Token);
        try
        {
            await foreach (var evt in events.Reader.ReadAllAsync(lifetime.Token)) yield return evt;
        }
        finally
        {
            await lifetime.CancelAsync();
            await worker;
        }
    }

    private async Task WorkerAsync(ChannelWriter<AgentEvent> writer, CancellationToken ct)
    {
        var active = false;
        try
        {
            Interlocked.Exchange(ref _ready, 1);
            writer.TryWrite(AgentEvent.Ready.Instance);
            await foreach (var sentence in _input.Reader.ReadAllAsync(ct))
            {
                Interlocked.Exchange(ref _ready, 0);
                active = true;
                var turnCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                Interlocked.Exchange(ref _activeTurn, turnCts);
                var interrupted = false;
                try
                {
                    writer.TryWrite(AgentEvent.TurnStart.Instance);
                    await RunTurnAsync(sentence, writer, turnCts.Token);
                    writer.TryWrite(AgentEvent.TurnComplete.Instance);
                    active = false;
                }
                catch (OperationCanceledException) when (turnCts.IsCancellationRequested && !ct.IsCancellationRequested)
                {
                    interrupted = true;
                    active = false;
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
            writer.TryWrite(new AgentEvent.Error($"hermes failed: {ex.Message}"));
            if (active) writer.TryWrite(AgentEvent.TurnComplete.Instance);
        }
        finally
        {
            Interlocked.Exchange(ref _activeTurn, null);
            Interlocked.Exchange(ref _ready, 0);
            _input.Writer.TryComplete();
            writer.TryComplete();
        }
    }

    private async Task RunTurnAsync(string sentence, ChannelWriter<AgentEvent> writer, CancellationToken ct)
    {
        var instructions = _launchOptions.ReadInstructions();
        var prompt = instructions.Length == 0
            ? sentence
            : $"<sancho_instructions>\n{instructions}\n</sancho_instructions>\n\n{sentence}";
        var args = new List<string>
        {
            "--in", Path.GetFullPath(_launchOptions.WorkingDirectory), "chat", "-q", prompt, "--format", "stream-json",
            "--oneshot"
        };
        if (_sessionId is not null) args.AddRange(["--resume", _sessionId]);
        var startInfo = _launchOptions.CreateStartInfo(Executable, args);
        _launchOptions.AppendAgentArguments(startInfo, PermissionArguments());
        await using var owned = OwnedAgentProcess.Start(startInfo, ct);
        var process = owned.Process;
        process.StandardInput.Close();
        var stderrTask = process.StandardError.ReadToEndAsync(ct);
        var terminal = false;
        var emittedText = false;
        var pendingText = new StringBuilder();


        void FlushText()
        {
            if (pendingText.Length == 0) return;
            writer.TryWrite(new AgentEvent.AssistantText(pendingText.ToString()));
            pendingText.Clear();
        }

        string? failure = null;
        try
        {
            while (await process.StandardOutput.ReadLineAsync(ct) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line)) continue;


                var trimmed = line.AsSpan().TrimStart();
                if (trimmed[0] is not ('{' or '[')) continue;
                using var doc = JsonDocument.Parse(line);
                var root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object)
                    throw new InvalidOperationException("Invalid Hermes stream event.");
                var id = String(root, "session_id");
                if (!string.IsNullOrWhiteSpace(id)) _sessionId = id;
                switch (String(root, "type"))
                {
                    case "text":
                        var text = String(root, "text");
                        if (text.Length > 0)
                        {
                            emittedText = true;
                            pendingText.Append(text);
                        }

                        break;
                    case "tool_use":
                        FlushText();
                        writer.TryWrite(new AgentEvent.ToolUse(String(root, "name"),
                            root.TryGetProperty("input", out var input) ? input.GetRawText() : ""));
                        break;
                    case "tool_result":
                        FlushText();
                        var toolId = String(root, "tool_call_id");
                        writer.TryWrite(new AgentEvent.ToolResult(toolId.Length > 0 ? toolId : String(root, "name"),
                            root.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True));
                        break;
                    case "result":
                        FlushText();
                        terminal = true;
                        if (root.TryGetProperty("exit_code", out var code) && code.TryGetInt32(out var value) &&
                            value != 0 || !string.IsNullOrEmpty(String(root, "error")))
                            failure = String(root, "error") is { Length: > 0 } detail
                                ? detail
                                : "Hermes reported a failed turn.";
                        if (!emittedText && String(root, "text") is { Length: > 0 } final)
                        {
                            emittedText = true;
                            writer.TryWrite(new AgentEvent.AssistantText(final));
                        }

                        break;
                }
            }

            await process.WaitForExitAsync(ct);
            ct.ThrowIfCancellationRequested();
            var stderr = await stderrTask;
            if (stderr.Length > 0) _logger.LogDebug("hermes stderr: {Text}", stderr);
            if (process.ExitCode != 0) failure ??= $"Hermes exited with code {process.ExitCode}: {stderr.Trim()}";
            if (!terminal) failure ??= "Hermes exited without a terminal result event.";
            if (_sessionId is null)
                failure ??= "Hermes did not report a session ID; continuation cannot be guaranteed.";
            if (failure is not null) throw new InvalidOperationException(failure);
        }
        finally
        {
            FlushText();
            await owned.StopAsync();
            await stderrTask;
        }
    }

    private string[] PermissionArguments()
        => _launchOptions.PermissionMode switch
        {
            null or "default" => Array.Empty<string>(),
            "skip-approvals" => ["--yolo"],
            var mode => throw new InvalidOperationException($"Unsupported Hermes permission mode '{mode}'.")
        };

    private static string String(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString() ?? ""
            : "";

    private static (int ExitCode, string Output) Capture(AgentLaunchOptions options, string[] args)
    {
        try
        {
            return CaptureAsync(options, args).GetAwaiter().GetResult();
        }
        catch (Exception)
        {
            return (-1, "");
        }
    }

    private static async Task<(int ExitCode, string Output)> CaptureAsync(AgentLaunchOptions options, string[] args)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var owned = OwnedAgentProcess.Start(options.CreateStartInfo(Executable, args), timeout.Token);
        owned.Process.StandardInput.Close();
        var stdout = owned.Process.StandardOutput.ReadToEndAsync(timeout.Token);
        var stderr = owned.Process.StandardError.ReadToEndAsync(timeout.Token);
        try
        {
            await owned.Process.WaitForExitAsync(timeout.Token);
            return (owned.Process.ExitCode, await stdout);
        }
        finally
        {
            await owned.StopAsync();
            await stdout;
            await stderr;
        }
    }
}