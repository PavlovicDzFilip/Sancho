using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;

namespace Sancho.Console.Agents;

public sealed class ClaudeCodeAgentService : AgentService
{
    private readonly string _executable;
    private readonly string _sessionRoot;
    private readonly string _targetDirectory;
    private readonly string _systemPrompt;
    private readonly string? _resumeSessionId;
    private readonly string _sessionId;
    private readonly ILogger<ClaudeCodeAgentService> _logger;
    private readonly Channel<string> _input = Channel.CreateUnbounded<string>();

    private Process? _process;
    private StreamWriter? _stdin;
    private readonly SemaphoreSlim _stdinGate = new(1, 1);
    private int _interruptRequested;
    private TaskCompletionSource? _turnComplete;
    private readonly HashSet<string> _completedResultIds = new(StringComparer.Ordinal);
    private int _ready;
    private readonly AgentLaunchOptions _launchOptions;

    public ClaudeCodeAgentService(
        string executable,
        string? sessionRoot,
        string? resumeSessionId,
        ILogger<ClaudeCodeAgentService> logger, AgentLaunchOptions? launchOptions = null)
    {
        _executable = executable;
        _sessionRoot = sessionRoot ?? DefaultSessionRoot();
        _launchOptions = launchOptions ?? new AgentLaunchOptions();
        _targetDirectory = _launchOptions.WorkingDirectory;
        _logger = logger;

        _systemPrompt = _launchOptions.Instructions ??
                        File.ReadAllText(EnsureSystemPrompt(_targetDirectory).Path).Trim();
        _resumeSessionId = resumeSessionId;
        _sessionId = resumeSessionId ?? Guid.NewGuid().ToString("D");
    }


    public override void Send(string sentence)
    {
        if (Interlocked.CompareExchange(ref _ready, 0, 1) != 1)
            throw new InvalidOperationException($"{_executable} is not ready to accept input.");
        if (!_input.Writer.TryWrite(sentence))
            throw new InvalidOperationException("Agent event stream has stopped.");
    }


    public override bool ContinueSession => _resumeSessionId is not null;


    public override bool Interrupt()
    {
        var completion = _turnComplete;
        if (completion is null || completion.Task.IsCompleted)
            return false;

        Interlocked.Exchange(ref _interruptRequested, 1);


        _ = Task.Run(WriteInterruptAsync);
        return true;
    }


    private async Task WriteInterruptAsync()
    {
        try
        {
            await _stdinGate.WaitAsync().ConfigureAwait(false);
            try
            {
                var stdin = _stdin;
                if (stdin is null)
                {
                    Interlocked.Exchange(ref _interruptRequested, 0);
                    return;
                }

                var json = new JsonObject
                {
                    ["type"] = "control_request",
                    ["request_id"] = Guid.NewGuid().ToString("D"),
                    ["request"] = new JsonObject { ["subtype"] = "interrupt" }
                }.ToJsonString();
                await stdin.WriteLineAsync(json).ConfigureAwait(false);
            }
            finally
            {
                _stdinGate.Release();
            }
        }
        catch (Exception ex)
        {
            Interlocked.Exchange(ref _interruptRequested, 0);
            _logger.LogWarning(ex, "Could not send an interrupt to {Executable}", _executable);
        }
    }


    public static IReadOnlyList<SessionSummary> ListSessions(
        string sessionRoot, string targetDirectory)
    {
        var dir = GetSessionsDirectory(sessionRoot, targetDirectory);
        if (!Directory.Exists(dir))
            return Array.Empty<SessionSummary>();

        return Directory.GetFiles(dir, "*.jsonl")
            .Select(file =>
            {
                var id = Path.GetFileNameWithoutExtension(file);
                return new SessionSummary(
                    id,
                    File.GetLastWriteTime(file),
                    GetSessionTitle(sessionRoot, targetDirectory, id),
                    SessionJson.GetSessionPreview(file, SessionJson.Format.ClaudeCode));
            })
            .OrderByDescending(s => s.LastActivity)
            .ToList();
    }


    public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) =>
        ListSessions(_sessionRoot, targetDirectory);


    public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages()
    {
        var file = ResolveSessionFile();
        return file is null
            ? Array.Empty<(bool IsUser, string Text)>()
            : SessionJson.ReadMessages(file, SessionJson.Format.ClaudeCode);
    }

    private string? ResolveSessionFile()
    {
        var dir = GetSessionsDirectory(_sessionRoot, _targetDirectory);
        if (!Directory.Exists(dir))
            return null;

        var path = Path.Combine(dir, _sessionId + ".jsonl");
        return File.Exists(path) ? path : null;
    }

    private static string GetSessionsDirectory(string sessionRoot, string targetDirectory) =>
        Path.Combine(sessionRoot, "projects", SessionJson.EncodeProjectDirectory(targetDirectory));


    private static string? GetSessionTitle(string sessionRoot, string targetDirectory, string id)
    {
        try
        {
            var path = Path.Combine(GetSessionsDirectory(sessionRoot, targetDirectory), id + ".title");
            if (!File.Exists(path))
                return null;

            var title = File.ReadAllText(path).Trim();
            return title.Length == 0 ? null : title;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }


    public static string DefaultSessionRoot()
    {
        var configured = Environment.GetEnvironmentVariable("CLAUDE_CONFIG_DIR");
        return string.IsNullOrWhiteSpace(configured)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".claude")
            : configured;
    }


    public const string DefaultSystemPrompt =
        """
        # Sancho Assistant

        You are a live assistant listening to someone speak. You receive transcribed sentences in realtime as they become available.

        ## Guidelines

        - **Be brief.** Respond only when action is needed or a question is asked. Don't respond to every sentence.
        - **Acknowledge.** Let the speaker know you heard them, but keep responses short and helpful.
        - **Execute commands.** When asked to run a command, use the Bash tool and report results clearly.

        """;


    public static (string Path, bool Created) EnsureSystemPrompt(string targetDirectory)
    {
        var promptPath = Path.Combine(targetDirectory, ".sancho.md");

        if (File.Exists(promptPath))
            return (promptPath, false);

        File.WriteAllText(promptPath, DefaultSystemPrompt);
        return (promptPath, true);
    }


    public override void VerifyAvailable() => VerifyAvailable(_executable);


    public static void VerifyAvailable(string executable)
    {
        var versionExit = RunCommand(executable, "--version");
        if (versionExit != 0)
            throw new InvalidOperationException(
                $"`{executable} --version` exited with code {versionExit}.");

        if (RunCommand(executable, "auth status") != 0)
            throw new InvalidOperationException(
                $"{executable} is not logged in. Run `{executable} auth login` and try again.");
    }

    private static int RunCommand(string executable, string args)
    {
        try
        {
            var psi = new ProcessStartInfo(executable, args)
            {
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using var proc = Process.Start(psi)!;
            var stdout = proc.StandardOutput.ReadToEndAsync();
            var stderr = proc.StandardError.ReadToEndAsync();
            if (!proc.WaitForExit(5_000))
            {
                proc.Kill(entireProcessTree: true);
                proc.WaitForExit(3_000);
                throw new TimeoutException($"`{executable} {args}` timed out.");
            }

            Task.WhenAll(stdout, stderr).Wait(TimeSpan.FromSeconds(3));
            return proc.ExitCode;
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException(
                $"Could not find `{executable}` CLI. " +
                "Make sure it is installed and on your PATH. " +
                Environment.NewLine +
                $"Error: {ex.Message}");
        }
    }


    public override async IAsyncEnumerable<AgentEvent> RunAsync(
        [EnumeratorCancellation] CancellationToken ct = default)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var events = Channel.CreateUnbounded<AgentEvent>();
        var worker = RunProcessAsync(events.Writer, lifetime.Token);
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

    private async Task RunProcessAsync(ChannelWriter<AgentEvent> writer, CancellationToken ct)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var readers = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var token = lifetime.Token;
        Task stdout = Task.CompletedTask, stderr = Task.CompletedTask, input = Task.CompletedTask;
        try
        {
            var arguments = new List<string>
            {
                "--print", "--verbose", "--input-format", "stream-json", "--output-format", "stream-json",
                _resumeSessionId is null ? "--session-id" : "--resume", _sessionId,
                "--append-system-prompt", _systemPrompt
            };
            var startInfo = _launchOptions.CreateStartInfo(_executable, arguments);
            _launchOptions.AppendAgentArguments(startInfo, PermissionArguments());
            await using var owned = OwnedAgentProcess.Start(startInfo, token);
            _process = owned.Process;
            _stdin = new StreamWriter(_process.StandardInput.BaseStream, new UTF8Encoding(false)) { AutoFlush = true };
            try
            {
                stdout = ReadStdoutAsync(_process, writer, readers.Token);
                stderr = ReadStderrAsync(_process, writer, readers.Token);
                input = ProcessInputAsync(writer, token);
                var exit = _process.WaitForExitAsync(token);
                var completed = await Task.WhenAny(exit, stdout, input);
                await completed;


                await lifetime.CancelAsync();
                await owned.StopAsync();
                readers.CancelAfter(TimeSpan.FromSeconds(3));
                await Task.WhenAll(stdout, stderr);
                if (!ct.IsCancellationRequested)
                {
                    writer.TryWrite(new AgentEvent.Error($"{_executable} process stopped unexpectedly"));
                    if (_turnComplete?.TrySetCanceled(CancellationToken.None) == true)
                        writer.TryWrite(AgentEvent.TurnComplete.Instance);
                }

                try
                {
                    await exit;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested)
                {
                }
            }
            finally
            {
                await lifetime.CancelAsync();
                await owned.StopAsync();
                await readers.CancelAsync();
                await Task.WhenAll(stdout, stderr, input);
                await _stdin.DisposeAsync();
                _stdin = null;
                _process = null;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            writer.TryWrite(new AgentEvent.Error($"{_executable} failed: {ex.Message}"));
            if (_turnComplete?.TrySetCanceled(CancellationToken.None) == true)
                writer.TryWrite(AgentEvent.TurnComplete.Instance);
        }
        finally
        {
            Interlocked.Exchange(ref _ready, 0);
            _input.Writer.TryComplete();
            writer.TryComplete();
        }
    }

    private string[] PermissionArguments()
        => _launchOptions.PermissionMode switch
        {
            null or "default" => Array.Empty<string>(),
            "accept-edits" => ["--permission-mode", "acceptEdits"],
            "plan" => ["--permission-mode", "plan"],
            "bypass-permissions" => ["--permission-mode", "bypassPermissions"],
            var mode => throw new InvalidOperationException($"Unsupported Claude permission mode '{mode}'.")
        };


    private async Task ProcessInputAsync(ChannelWriter<AgentEvent> writer, CancellationToken ct)
    {
        try
        {
            Interlocked.Exchange(ref _ready, 1);
            writer.TryWrite(AgentEvent.Ready.Instance);

            await foreach (var sentence in _input.Reader.ReadAllAsync(ct))
            {
                Interlocked.Exchange(ref _ready, 0);


                Interlocked.Exchange(ref _interruptRequested, 0);

                var tcs = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                _turnComplete = tcs;

                var json = new JsonObject
                {
                    ["type"] = "user",
                    ["message"] = new JsonObject { ["role"] = "user", ["content"] = sentence }
                }.ToJsonString();

                _logger.LogDebug("→ {Executable}: {Text}", _executable, sentence);
                writer.TryWrite(AgentEvent.TurnStart.Instance);
                await _stdinGate.WaitAsync(ct);
                try
                {
                    await _stdin!.WriteLineAsync(json);
                }
                finally
                {
                    _stdinGate.Release();
                }


                await tcs.Task.WaitAsync(ct);

                _turnComplete = null;
                ct.ThrowIfCancellationRequested();
                if (_process!.HasExited)
                    return;
                Interlocked.Exchange(ref _ready, 1);
                writer.TryWrite(AgentEvent.Ready.Instance);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (IOException ex)
        {
            writer.TryWrite(new AgentEvent.Error(
                $"{_executable} process connection lost: {ex.Message}"));
        }
    }


    private async Task ReadStdoutAsync(
        Process process, ChannelWriter<AgentEvent> writer, CancellationToken ct)
    {
        try
        {
            using var reader = new StreamReader(process.StandardOutput.BaseStream, Encoding.UTF8);

            while (await reader.ReadLineAsync(ct) is { } line)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;

                _logger.LogDebug("← {Executable}: {Line}", _executable, line);

                try
                {
                    using var doc = JsonDocument.Parse(line);
                    HandleStreamMessage(doc.RootElement, writer);
                }
                catch (Exception ex) when (ex is JsonException or InvalidOperationException)
                {
                    writer.TryWrite(new AgentEvent.Status(line, AgentStatusKind.Info));
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (IOException)
        {
        }
    }


    private static async Task ReadStderrAsync(
        Process process, ChannelWriter<AgentEvent> writer, CancellationToken ct)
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


    private void HandleStreamMessage(JsonElement root, ChannelWriter<AgentEvent> writer)
    {
        if (root.ValueKind != JsonValueKind.Object) return;
        var type = root.TryGetProperty("type", out var tp) ? tp.GetString() : null;

        switch (type)
        {
            case "system":
                break;

            case "assistant":
                HandleAssistantMessage(root, writer);
                break;

            case "user":
                HandleUserMessage(root, writer);
                break;

            case "result":
                if (root.TryGetProperty("uuid", out var uuid) && uuid.ValueKind == JsonValueKind.String
                                                              && !_completedResultIds.Add(uuid.GetString()!)) break;
                var completion = _turnComplete;
                if (completion is null || completion.Task.IsCompleted) break;
                if (Interlocked.Exchange(ref _interruptRequested, 0) == 1)
                {
                    writer.TryWrite(AgentEvent.TurnInterrupted.Instance);
                    completion.TrySetResult();
                    break;
                }

                var subtype = root.TryGetProperty("subtype", out var st) && st.ValueKind == JsonValueKind.String
                    ? st.GetString()
                    : null;
                var failed = root.TryGetProperty("is_error", out var error) && error.ValueKind == JsonValueKind.True
                             || subtype?.StartsWith("error", StringComparison.Ordinal) == true;
                if (failed)
                {
                    var details = root.TryGetProperty("errors", out var errors) &&
                                  errors.ValueKind == JsonValueKind.Array
                        ? string.Join("; ",
                            errors.EnumerateArray().Select(e =>
                                e.ValueKind == JsonValueKind.String ? e.GetString() : e.GetRawText()))
                        : null;
                    if (string.IsNullOrWhiteSpace(details) && root.TryGetProperty("result", out var result) &&
                        result.ValueKind == JsonValueKind.String)
                        details = result.GetString();
                    writer.TryWrite(new AgentEvent.Error(details ?? subtype ?? "Claude turn failed"));
                }

                writer.TryWrite(AgentEvent.TurnComplete.Instance);
                completion.TrySetResult();
                break;
        }
    }

    private static void HandleAssistantMessage(JsonElement root, ChannelWriter<AgentEvent> writer)
    {
        if (!root.TryGetProperty("message", out var msg))
            return;

        if (msg.TryGetProperty("content", out var content)
            && content.ValueKind == JsonValueKind.Array)
        {
            foreach (var block in content.EnumerateArray())
            {
                var blockType = block.TryGetProperty("type", out var bt) ? bt.GetString() : null;

                switch (blockType)
                {
                    case "text":
                    {
                        var text = block.TryGetProperty("text", out var t) ? t.GetString() : null;
                        if (!string.IsNullOrEmpty(text))
                            writer.TryWrite(new AgentEvent.AssistantText(text));
                        break;
                    }

                    case "tool_use":
                    {
                        var toolName = block.TryGetProperty("name", out var tn) ? tn.GetString() : "?";
                        var preview = FormatToolPreview(toolName!,
                            block.TryGetProperty("input", out var ti) ? ti : default);
                        writer.TryWrite(new AgentEvent.ToolUse(toolName!, preview));
                        break;
                    }
                }
            }
        }
    }

    private static void HandleUserMessage(JsonElement root, ChannelWriter<AgentEvent> writer)
    {
        if (!root.TryGetProperty("message", out var msg))
            return;
        if (!msg.TryGetProperty("content", out var content)
            || content.ValueKind != JsonValueKind.Array)
            return;

        foreach (var block in content.EnumerateArray())
        {
            var blockType = block.TryGetProperty("type", out var bt) ? bt.GetString() : null;
            if (blockType != "tool_result")
                continue;

            var toolId = block.TryGetProperty("tool_use_id", out var tid)
                ? tid.GetString()
                : "?";
            var isError = block.TryGetProperty("is_error", out var ie) && ie.GetBoolean();
            writer.TryWrite(new AgentEvent.ToolResult(toolId!, isError));
        }
    }

    private static string FormatToolPreview(string name, JsonElement input)
    {
        if (input.ValueKind != JsonValueKind.Object)
            return name;

        if (input.TryGetProperty("command", out var cmd))
        {
            var c = cmd.GetString() ?? "";
            return c.Length > 80 ? c[..80] + "…" : c;
        }

        foreach (var prop in input.EnumerateObject())
        {
            if (prop.Name is "description" or "message" or "query" or "path" or "file_path")
            {
                var v = prop.Value.GetString() ?? "";
                return v.Length > 80 ? v[..80] + "…" : v;
            }
        }

        return input.GetRawText().Length > 80
            ? input.GetRawText()[..80] + "…"
            : input.GetRawText();
    }
}