using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Console;
using Sancho.Console.Agents;
using Sancho.Console.Audio;
using Sancho.Console.Cli;
using Sancho.Console.Orchestration;
using Xunit;

namespace Sancho.Tests;

/// <summary>
/// A continued session is picked before the workspace and its prior messages
/// appear in the chat in order before any live content.
/// </summary>
[Collection("Console capture")]
public class ContinueDisplayTests
{
    [Fact]
    public void Continue_PrintsPriorSessionMessagesInOrderBeforeLive()
    {
        var display = new Display();
        var agent = new ContinuingAgent();
        var orchestrator = OrchestratorTestSeams.Create(
            audioSourceFactory: null!,
            transcriptionService: null!,
            cliArgs: CliArgs.Parse(["--continue"]),
            agentService: agent,
            display: display,
            micMonitor: new AudioLevelMonitor(),
            logger: NullLogger<Orchestrator>.Instance);

        var original = System.Console.Out;
        using var output = new StringWriter();
        try
        {
            System.Console.SetOut(output);
            orchestrator.PrintContinuedSession();
            display.History.AppendLine("💬 live line");
        }
        finally
        {
            System.Console.SetOut(original);
        }

        var text = output.ToString();
        var user = text.IndexOf("💬 user one", StringComparison.Ordinal);
        var assistant = text.IndexOf("🤖 assistant one", StringComparison.Ordinal);
        var live = text.IndexOf("💬 live line", StringComparison.Ordinal);

        Assert.True(user >= 0 && assistant > user && live > assistant,
            $"expected user < assistant < live, got {user}, {assistant}, {live}: {text}");
    }

    private sealed class ContinuingAgent : AgentService
    {
        public override bool ContinueSession => true;
        public override bool Interrupt() => false;
        public override void Send(string sentence) { }
        public override void VerifyAvailable() { }
        public override IReadOnlyList<SessionSummary> ListSessions(string targetDirectory) => [];

        public override IReadOnlyList<(bool IsUser, string Text)> GetSessionMessages()
            => [(true, "user one"), (false, "assistant one")];

        public override IAsyncEnumerable<AgentEvent> RunAsync(CancellationToken ct = default)
            => Empty();

        private static async IAsyncEnumerable<AgentEvent> Empty()
        {
            await Task.CompletedTask;
            yield break;
        }
    }
}
