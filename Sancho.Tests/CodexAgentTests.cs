using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console.Agents;
using Xunit;
namespace Sancho.Tests;
public class CodexAgentTests
{
    [Fact]
    public void WindowsNpmInstallLaunchesNodeWithoutShellParsing()
    {
        var root = Path.Combine(Path.GetTempPath(), "sancho codex & launch " + Guid.NewGuid());
        var entrypoint = Path.Combine(root, "node_modules", "@openai", "codex", "bin", "codex.js");
        Directory.CreateDirectory(Path.GetDirectoryName(entrypoint)!);
        try
        {
            File.WriteAllText(Path.Combine(root, "codex.cmd"), "@rem npm shim");
            File.WriteAllText(Path.Combine(root, "node.exe"), "fixture");
            File.WriteAllText(entrypoint, "// official entrypoint fixture");
            var launch = CodexCli.ResolveLaunch(new[] { root }, windows: true);
            var prompt = "literal & | < > %PATH% \"quotes\"\nnext line";
            var info = launch.CreateStartInfo(new AgentLaunchOptions { WorkingDirectory = root }, new[] { "exec", "--json", prompt });
            Assert.Equal(Path.Combine(root, "node.exe"), info.FileName);
            Assert.Equal(new[] { entrypoint, "exec", "--json", prompt }, info.ArgumentList);
            Assert.False(info.UseShellExecute);
            Assert.True(info.RedirectStandardInput);
            Assert.Equal(root, info.WorkingDirectory);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void WindowsNpmInstallFindsNodeInAnotherPathDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "sancho-codex-node-" + Guid.NewGuid());
        var npm = Path.Combine(root, "npm");
        var node = Path.Combine(root, "node");
        var entrypoint = Path.Combine(npm, "node_modules", "@openai", "codex", "bin", "codex.js");
        Directory.CreateDirectory(Path.GetDirectoryName(entrypoint)!);
        Directory.CreateDirectory(node);
        try
        {
            File.WriteAllText(Path.Combine(npm, "codex.cmd"), "fixture");
            File.WriteAllText(entrypoint, "fixture");
            File.WriteAllText(Path.Combine(node, "node.exe"), "fixture");
            var launch = CodexCli.ResolveLaunch(new[] { npm, node }, windows: true);
            Assert.Equal(Path.Combine(node, "node.exe"), launch.Executable);
            Assert.Equal(new[] { entrypoint }, launch.PrefixArguments);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(true, ".exe")]
    [InlineData(false, "")]
    public void NativeInstallLaunchesDirectly(bool windows, string extension)
    {
        var root = Path.Combine(Path.GetTempPath(), "sancho-codex-native-" + Guid.NewGuid());
        Directory.CreateDirectory(root);
        var executable = Path.Combine(root, "codex" + extension);
        try
        {
            File.WriteAllText(executable, "fixture");
            if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(executable, UnixFileMode.UserRead | UnixFileMode.UserExecute);
            var launch = CodexCli.ResolveLaunch(new[] { root }, windows);
            Assert.Equal(executable, launch.Executable);
            Assert.Empty(launch.PrefixArguments);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public void IncompleteWindowsNpmInstallFailsWithoutRunningWrapper(bool entrypointExists, bool nodeExists)
    {
        var root = Path.Combine(Path.GetTempPath(), "sancho-codex-missing-" + Guid.NewGuid());
        var entrypoint = Path.Combine(root, "node_modules", "@openai", "codex", "bin", "codex.js");
        Directory.CreateDirectory(Path.GetDirectoryName(entrypoint)!);
        try
        {
            File.WriteAllText(Path.Combine(root, "codex.cmd"), "fixture");
            if (entrypointExists) File.WriteAllText(entrypoint, "fixture");
            if (nodeExists) File.WriteAllText(Path.Combine(root, "node.exe"), "fixture");
            Assert.Throws<InvalidOperationException>(() => CodexCli.ResolveLaunch(new[] { root }, windows: true));
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task<(List<AgentEvent> Events, string[] Arguments, string Input)> Run(string[] lines, string? resumed = null, int turns = 1, string sentence = "-literal prompt", bool startupFlood = false, string[]? agentArguments = null)
    {
        var dir = Path.Combine(Path.GetTempPath(), "sancho-codex-" + Guid.NewGuid());
        Directory.CreateDirectory(dir);
        var script = Path.Combine(dir, "script");
        var capture = Path.Combine(dir, "capture");
        var input = Path.Combine(dir, "input");
        var steps = new List<object> { new { kind = "capture", value = capture }, new { kind = "read", value = input } };
        if (startupFlood)
        {
            steps.InsertRange(1, Enumerable.Range(0, 100).SelectMany(_ => new object[] { new { kind = "stdout", value = new string('o', 1024) }, new { kind = "stderr", value = new string('e', 1024) } }));
        }
        steps.AddRange(lines.Select(value => (object)new { kind = "stdout", value }));
        await File.WriteAllLinesAsync(script, steps.Select(step => JsonSerializer.Serialize(step)), TestContext.Current.CancellationToken);
        var options = new AgentLaunchOptions { Executable = "dotnet", WorkingDirectory = dir, Instructions = "keep \"quotes\"\nnext line", PrefixArguments = new[] { Path.Combine(AppContext.BaseDirectory, "process-test-host", "Sancho.ProcessTestHost.dll"), "script", script } };
        options = options with { AdditionalAgentArguments = agentArguments ?? [] };
        var service = new CodexAgentService(resumed, NullLogger<CodexAgentService>.Instance, options);
        using var lifetime = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        var events = new List<AgentEvent>();
        var sent = 0;
        try
        {
            await foreach (var evt in service.RunAsync(lifetime.Token))
            {
                events.Add(evt);
                if (evt is AgentEvent.Ready)
                {
                    if (sent++ < turns) service.Send(sentence);
                    else lifetime.Cancel();
                }
            }
            using var captureDoc = JsonDocument.Parse(await File.ReadAllTextAsync(capture, TestContext.Current.CancellationToken));
            Assert.Equal(dir, captureDoc.RootElement.GetProperty("directory").GetString());
            return (events, captureDoc.RootElement.GetProperty("arguments").EnumerateArray().Select(a => a.GetString()!).ToArray(), await File.ReadAllTextAsync(input, TestContext.Current.CancellationToken));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("thread-123")]
    public async Task ExecOptionsPrecedeResumeOnFollowingTurns(string? resumed)
    {
        var result = await Run(["{\"type\":\"thread.started\",\"thread_id\":\"thread-123\"}", "{\"type\":\"turn.completed\"}"],
            resumed: resumed, turns: 2, agentArguments: ["--sandbox", "read-only"]);
        Assert.Equal(new[] { "exec", "--sandbox", "read-only", "resume", "thread-123" }, result.Arguments.Take(5));
        Assert.Equal(2, result.Events.OfType<AgentEvent.TurnComplete>().Count());
    }

    [Fact]
    public async Task TwoTurnsResumeAndPreserveInstructionsAndLiteralInput()
    {
        var result = await Run(new[] { "{\"type\":\"thread.started\",\"thread_id\":\"thread-123\"}", "{\"type\":\"item.completed\",\"item\":{\"id\":\"a\",\"type\":\"agent_message\",\"text\":\"answer\"}}", "{\"type\":\"turn.completed\"}" }, turns: 2);
        Assert.Equal(new[] { "exec", "resume", "thread-123", "--json", "-c", "developer_instructions=" + JsonSerializer.Serialize("keep \"quotes\"\nnext line"), "-" }, result.Arguments);
        Assert.Equal(2, result.Events.OfType<AgentEvent.TurnComplete>().Count());
        Assert.Equal(2, result.Events.OfType<AgentEvent.AssistantText>().Count());
        Assert.Equal(2, result.Input.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.DoesNotContain(result.Events, e => e is AgentEvent.Error);
    }

    [Fact]
    public async Task ToolsErrorsDuplicatesAndMalformedEventsAreHandled()
    {
        var result = await Run(new[] {
            "[]", "not JSON", "{\"type\":\"thread.started\",\"thread_id\":\"thread-123\"}",
            "{\"type\":\"item.started\",\"item\":{\"id\":\"t\",\"type\":\"command_execution\",\"command\":\"echo hi\"}}",
            "{\"type\":\"item.updated\",\"item\":{\"id\":\"t\",\"type\":\"command_execution\"}}",
            "{\"type\":\"item.completed\",\"item\":{\"id\":\"t\",\"type\":\"command_execution\",\"exit_code\":1}}",
            "{\"type\":\"item.completed\",\"item\":{\"id\":\"a\",\"type\":\"agent_message\",\"text\":\"answer\"}}",
            "{\"type\":\"item.completed\",\"item\":{\"id\":\"a\",\"type\":\"agent_message\",\"text\":\"answer\"}}",
            "{\"type\":\"turn.failed\",\"error\":{\"message\":\"quota\"}}" });
        Assert.Single(result.Events.OfType<AgentEvent.ToolUse>());
        Assert.Equal(new AgentEvent.ToolResult("t", true), Assert.Single(result.Events.OfType<AgentEvent.ToolResult>()));
        Assert.Single(result.Events.OfType<AgentEvent.AssistantText>());
        Assert.Contains(result.Events, e => e is AgentEvent.Error { Message: "quota" });
        Assert.Single(result.Events.OfType<AgentEvent.TurnComplete>());
    }

    [Fact]
    public async Task MissingThreadIdStopsInsteadOfStartingFreshConversation()
    {
        var result = await Run(new[] { "{\"type\":\"turn.completed\"}" });
        Assert.Single(result.Events.OfType<AgentEvent.Ready>());
        Assert.Single(result.Events.OfType<AgentEvent.TurnComplete>());
        Assert.Contains(result.Events, e => e is AgentEvent.Error error && error.Message.Contains("thread ID"));
    }
    [Fact]
    public void SessionsFilterMetadataByDirectory()
    {
        var root = Path.Combine(Path.GetTempPath(), "sancho-codex-sessions-" + Guid.NewGuid());
        var sessions = Path.Combine(root, "sessions");
        Directory.CreateDirectory(sessions);
        try
        {
            var target = Path.Combine(root, "target");
            var other = Path.Combine(root, "other");
            File.WriteAllText(Path.Combine(sessions, "rollout-aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa.jsonl"), JsonSerializer.Serialize(new { type = "session_meta", payload = new { cwd = target, source = "cli" } }));
            File.WriteAllText(Path.Combine(sessions, "rollout-bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb.jsonl"), JsonSerializer.Serialize(new { type = "session_meta", payload = new { cwd = other, source = "cli" } }));
            Assert.Equal(2, CodexAgentService.ListAllSessions(root).Count);
            Assert.Equal("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa", Assert.Single(CodexAgentService.ListAllSessions(root, target)).Id);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void SessionResumeClassificationRequiresPositiveRootMetadata()
    {
        var root = Path.Combine(Path.GetTempPath(), "sancho-codex-classification-" + Guid.NewGuid());
        var sessions = Path.Combine(root, "sessions");
        Directory.CreateDirectory(sessions);
        try
        {
            string FileFor(string id) => Path.Combine(sessions, $"rollout-{id}.jsonl");
            File.WriteAllText(FileFor("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa"),
                "{\"type\":\"session_meta\",\"payload\":{\"source\":\"cli\"}}\n");
            File.WriteAllText(FileFor("bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb"),
                "{\"type\":\"session_meta\",\"payload\":{\"source\":{\"subagent\":{\"thread_spawn\":{}}},\"parent_thread_id\":\"root\",\"agent_nickname\":\"Scout\"}}\n");
            File.WriteAllText(FileFor("cccccccc-cccc-cccc-cccc-cccccccccccc"),
                "{\"type\":\"session_meta\",\"payload\":{\"cwd\":\"/project\"}}\n");
            File.WriteAllText(FileFor("dddddddd-dddd-dddd-dddd-dddddddddddd"), "not-json\n");
            File.WriteAllText(FileFor("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee"), "{}\n");

            var listed = CodexAgentService.ListAllSessions(root, targetDirectory: null,
                file => "preview", file =>
                {
                    if (file == FileFor("eeeeeeee-eeee-eeee-eeee-eeeeeeeeeeee"))
                        throw new IOException("unreadable metadata");
                    using var document = JsonDocument.Parse(File.ReadAllText(file));
                    return document.RootElement.TryGetProperty("payload", out var payload)
                        ? payload.GetRawText()
                        : null;
                });

            Assert.Equal(AgentService.ResumeClassification.Root, listed.Single(s => s.Id.StartsWith("aaaaaaaa", StringComparison.Ordinal)).Resume);
            var child = listed.Single(s => s.Id.StartsWith("bbbbbbbb", StringComparison.Ordinal));
            Assert.Equal(AgentService.ResumeClassification.Subagent, child.Resume);
            Assert.Equal("root", child.ParentThreadId);
            Assert.Equal("Scout", child.SubagentName);
            Assert.Equal(AgentService.ResumeClassification.Unknown, listed.Single(s => s.Id.StartsWith("cccccccc", StringComparison.Ordinal)).Resume);
            Assert.Equal(AgentService.ResumeClassification.Unknown, listed.Single(s => s.Id.StartsWith("dddddddd", StringComparison.Ordinal)).Resume);
            Assert.Equal(AgentService.ResumeClassification.Unknown, listed.Single(s => s.Id.StartsWith("eeeeeeee", StringComparison.Ordinal)).Resume);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void SessionPreviewIoFailureDoesNotAbortListing()
    {
        var root = Path.Combine(Path.GetTempPath(), "sancho-codex-sessions-" + Guid.NewGuid());
        var sessions = Path.Combine(root, "sessions");
        Directory.CreateDirectory(sessions);
        try
        {
            var locked = Path.Combine(sessions, "rollout-aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa.jsonl");
            var readable = Path.Combine(sessions, "rollout-bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb.jsonl");
            File.WriteAllText(locked, "{}");
            File.WriteAllText(readable, "{}");

            var listed = CodexAgentService.ListAllSessions(root, targetDirectory: null, getPreview: file =>
            {
                if (file == locked)
                    throw new IOException("Session is being written.");

                return "Readable session";
            });

            Assert.Equal(2, listed.Count);
            Assert.Equal("(no messages)", listed.Single(session => session.Id.StartsWith("aaaaaaaa", StringComparison.Ordinal)).Preview);
            Assert.Equal("Readable session", listed.Single(session => session.Id.StartsWith("bbbbbbbb", StringComparison.Ordinal)).Preview);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void UnauthorizedPreviewAndMetadataReadsKeepSessionListedButUnresumable()
    {
        var root = Path.Combine(Path.GetTempPath(), "sancho-codex-denied-session-" + Guid.NewGuid());
        var sessions = Path.Combine(root, "sessions");
        Directory.CreateDirectory(sessions);
        const string id = "aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa";
        var file = Path.Combine(sessions, $"rollout-{id}.jsonl");
        File.WriteAllText(file, "{\"type\":\"session_meta\",\"payload\":{\"source\":\"cli\"}}\n");
        try
        {
            var listed = CodexAgentService.ListAllSessions(root, targetDirectory: null,
                _ => throw new UnauthorizedAccessException("preview denied"),
                _ => throw new UnauthorizedAccessException("metadata denied"));
            var session = Assert.Single(listed);
            Assert.Equal("(no messages)", session.Preview);
            Assert.Equal(AgentService.ResumeClassification.Unknown, session.Resume);

            var catalog = new AgentCatalog(
                NullLoggerFactory.Instance,
                new AgentLaunchOptions { WorkingDirectory = root },
                (_, _) => listed);
            Assert.IsType<ThreadResolution.Fresh>(catalog.ResolveThread("codex", root, pinned: null));
            Assert.IsType<ThreadResolution.PinnedUnavailable>(catalog.ResolveThread("codex", root, id));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void SessionMessageIoFailureFallsBackToEmptyHistory()
    {
        var messages = CodexAgentService.ReadSessionMessages(
            "active-rollout.jsonl",
            _ => throw new IOException("Session is being written."));

        Assert.Empty(messages);
    }

    [Theory]
    [InlineData("file_change")]
    [InlineData("mcp_tool_call")]
    [InlineData("web_search")]
    public async Task CompletedToolsWithoutStartStillProduceMatchingEvents(string toolType)
    {
        var line = JsonSerializer.Serialize(new { type = "item.completed", item = new { id = "tool-7", type = toolType, status = "completed" } });
        var result = await Run(new[] { line, "{\"type\":\"turn.completed\"}" }, resumed: "existing-session");
        Assert.Equal(toolType, Assert.Single(result.Events.OfType<AgentEvent.ToolUse>()).Name);
        Assert.Equal(new AgentEvent.ToolResult("tool-7", false), Assert.Single(result.Events.OfType<AgentEvent.ToolResult>()));
        Assert.DoesNotContain(result.Events, e => e is AgentEvent.Error);
    }
    [Fact]
    public async Task MissingTerminalEventIsAnError()
    {
        var result = await Run(new[] { "{\"type\":\"thread.started\",\"thread_id\":\"thread-123\"}" });
        Assert.Contains(result.Events, e => e is AgentEvent.Error error && error.Message.Contains("terminal turn"));
        Assert.Single(result.Events.OfType<AgentEvent.TurnComplete>());
        Assert.Single(result.Events.OfType<AgentEvent.Ready>());
    }

    [Fact]
    public async Task MismatchedResumeThreadIsAnError()
    {
        var result = await Run(new[] { "{\"type\":\"thread.started\",\"thread_id\":\"wrong-thread\"}", "{\"type\":\"turn.completed\"}" }, resumed: "requested-thread");
        Assert.Contains(result.Events, e => e is AgentEvent.Error error && error.Message.Contains("different thread"));
        Assert.Single(result.Events.OfType<AgentEvent.TurnComplete>());
        Assert.Single(result.Events.OfType<AgentEvent.Ready>());
    }

    [Fact]
    public async Task StartupOutputAndLargeInputAreDrainedConcurrently()
    {
        var sentence = new string('x', 256 * 1024);
        var result = await Run(new[] { "{\"type\":\"thread.started\",\"thread_id\":\"thread-123\"}", "{\"type\":\"turn.completed\"}" }, sentence: sentence, startupFlood: true);
        Assert.Equal(sentence + Environment.NewLine, result.Input);
        Assert.DoesNotContain(result.Events, e => e is AgentEvent.Error);
        Assert.Single(result.Events.OfType<AgentEvent.TurnComplete>());
    }
}
