using System.Reflection;
using System.Runtime.CompilerServices;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

[CollectionDefinition("Console capture", DisableParallelization = true)]
public sealed class ConsoleCaptureCollection;

[Collection("Console capture")]
public class AgentStatusDisplayTests
{
    [Fact]
    public async Task AgentErrorIsKeptInHistoryAndPrintedOnceInPlainMode()
    {
        const string message = "codex exited with code 1";
        var original = System.Console.Out;
        using var output = new StringWriter();
        using var lifetime = new CancellationTokenSource();
        using var display = new Display(output, () => (80, 24), OutputMode.Plain);
        var logger = new ListLogger<Orchestrator>();
        var orchestrator = OrchestratorTestSeams.Create(
            audioSourceFactory: null!, transcriptionService: null!, cliArgs: CliArgs.Parse([]),
            agentService: null, display: display, micMonitor: null!, logger: logger);
        try
        {
            System.Console.SetOut(output);
            var consume = typeof(Orchestrator).GetMethod("ConsumeAgentEventsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)consume.Invoke(orchestrator, [Events(lifetime, TestContext.Current.CancellationToken), lifetime])!;
        }
        finally { System.Console.SetOut(original); }

        Assert.Contains(message, OrchestratorTestSeams.History(display));
        Assert.Equal(1, Count(output.ToString(), message));
        Assert.DoesNotContain(logger.Entries, entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Error);

        static async IAsyncEnumerable<AgentEvent> Events(
            CancellationTokenSource source, [EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            yield return new AgentEvent.Error(message);
            await source.CancelAsync();
        }
    }

    [Fact]
    public async Task InteractiveAgentErrorStaysInHistoryWithoutRawConsoleLine()
    {
        const string message = "codex exited with code 1";
        var original = System.Console.Out;
        using var output = new StringWriter();
        using var lifetime = new CancellationTokenSource();
        using var display = new Display(output, () => (80, 24), OutputMode.Interactive);
        var logger = new ListLogger<Orchestrator>();
        var orchestrator = OrchestratorTestSeams.Create(
            audioSourceFactory: null!, transcriptionService: null!, cliArgs: CliArgs.Parse([]),
            agentService: null, display: display, micMonitor: null!, logger: logger);
        try
        {
            System.Console.SetOut(output);
            var consume = typeof(Orchestrator).GetMethod("ConsumeAgentEventsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)consume.Invoke(orchestrator, [Events(lifetime, TestContext.Current.CancellationToken), lifetime])!;
        }
        finally { System.Console.SetOut(original); }

        Assert.Contains(message, OrchestratorTestSeams.History(display));
        Assert.DoesNotContain(message, output.ToString());
        Assert.DoesNotContain(logger.Entries, entry => entry.Level == Microsoft.Extensions.Logging.LogLevel.Error);

        static async IAsyncEnumerable<AgentEvent> Events(
            CancellationTokenSource source, [EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            yield return new AgentEvent.Error(message);
            await source.CancelAsync();
        }
    }

    [Theory]
    [InlineData(AgentStatusKind.Stderr)]
    [InlineData(AgentStatusKind.Info)]
    public async Task DiagnosticsAndAssistantTextPrintOnceWithoutAnsiInPlainMode(AgentStatusKind kind)
    {
        const string diagnostic = "ERROR rmcp::transport::worker: worker quit with fatal: Transport channel closed";
        var original = System.Console.Out;
        using var output = new StringWriter();
        using var lifetime = new CancellationTokenSource();
        var display = new Display();
        var orchestrator = OrchestratorTestSeams.Create(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse([]),
            agentService: null,
            display: display,
            micMonitor: null!);
        try
        {
            System.Console.SetOut(output);
            var consume = typeof(Orchestrator).GetMethod("ConsumeAgentEventsAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            await (Task)consume.Invoke(orchestrator, [Events(lifetime, TestContext.Current.CancellationToken), lifetime])!;
        }
        finally { System.Console.SetOut(original); }
        var text = output.ToString();
        Assert.Equal(1, Count(text, diagnostic));
        Assert.Equal(1, Count(text, "Hey! I'm here and listening."));
        Assert.DoesNotContain("\e[", text);

        async IAsyncEnumerable<AgentEvent> Events(CancellationTokenSource source, [EnumeratorCancellation] CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            yield return new AgentEvent.Status(diagnostic, kind);
            yield return new AgentEvent.AssistantText("Hey! I'm here and listening.");
            await source.CancelAsync();
        }
    }

    private static int Count(string text, string needle)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }
}
