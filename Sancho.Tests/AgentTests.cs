using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Agents;
using Sancho.History;
using Sancho.Providers;
using Sancho.Shell;
using Sancho.Storage;

namespace Sancho.Tests;

public class AgentTests
{
    [Fact]
    public async Task SendTypedLine_ShellCommand_RecordsItsOutputInHistoryAndTheFile()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            var taken = false;
            await WhenAsync(agent, () => taken = agent.SendTypedLine("!Write-Output hello"), () => agent.History.OfType<ShellCommandRan>().Any());

            Assert.True(taken);
            var ran = Assert.Single(agent.History.OfType<ShellCommandRan>());
            Assert.Equal("Write-Output hello", ran.Command);
            Assert.Equal("hello", ran.Output);
            Assert.Equal(0, ran.ExitCode);
            Assert.True(File.Exists(home.HistoryPath(agent.Id)));

            var reloaded = NewList(home, provider);
            reloaded.Load();
            Assert.Equal(ran, Assert.Single(Assert.Single(reloaded.Agents).History));
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task SendTypedLine_ShellCommand_RunsInTheAgentsDirectory()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            await WhenAsync(agent, () => agent.SendTypedLine("!(Get-Location).Path"), () => agent.History.OfType<ShellCommandRan>().Any());

            Assert.Equal(agent.Directory, Assert.Single(agent.History.OfType<ShellCommandRan>()).Output);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task SendTypedLine_ExitThree_ShowsExit3()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            await WhenAsync(agent, () => agent.SendTypedLine("!exit 3"), () => agent.History.OfType<ShellCommandRan>().Any());

            Assert.Contains(new HistoryLine("exit 3", HistoryLineStyle.Dim), agent.HistoryLines());
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task SendTypedLine_SecondCommandWhileTheFirstRuns_WaitsAndRunsNext()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            IReadOnlyList<string> waiting = [];
            IReadOnlyList<HistoryLine> lines = [];
            await WhenAsync(
                agent,
                () =>
                {
                    agent.SendTypedLine("!Start-Sleep -Milliseconds 800; Write-Output first");
                    agent.SendTypedLine("!Write-Output second");
                    waiting = agent.WaitingShellCommands;
                    lines = agent.HistoryLines();
                },
                () => agent.History.OfType<ShellCommandRan>().Count() == 2);

            Assert.Equal(new[] { "Write-Output second" }, waiting);
            Assert.Equal(new HistoryLine("! Write-Output second  (waiting)", HistoryLineStyle.Dim), lines.Last());
            Assert.Equal(
                new[] { "Start-Sleep -Milliseconds 800; Write-Output first", "Write-Output second" },
                agent.History.OfType<ShellCommandRan>().Select(ran => ran.Command));
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Stop_RunningShellCommand_RecordsItAsInterrupted()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            await WhenAsync(agent, () => agent.SendTypedLine("!ping -n 30 127.0.0.1"), () => ShowsReply(agent));
            await WhenAsync(agent, agent.Stop, () => agent.History.OfType<ShellCommandRan>().Any());

            var ran = Assert.Single(agent.History.OfType<ShellCommandRan>());
            Assert.Null(ran.ExitCode);
            Assert.Contains(new HistoryLine("(interrupted)", HistoryLineStyle.Dim), agent.HistoryLines());
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void SendTypedLine_SlashCommand_ShowsTheNoteWithoutSavingIt()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);

        Assert.True(agent.SendTypedLine("/compact"));

        var notice = Assert.IsType<Notice>(Assert.Single(agent.History));
        Assert.Equal("Slash commands aren't supported.", notice.Text);
        Assert.False(notice.IsError);
        Assert.False(File.Exists(home.HistoryPath(agent.Id)));
        var reloaded = NewList(home, provider);
        reloaded.Load();
        Assert.Empty(Assert.Single(reloaded.Agents).History);
    }

    [Fact]
    public void SendTypedLine_OtherText_IsIgnored()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agent = NewList(home, provider).Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);

        Assert.False(agent.SendTypedLine("hello"));
        Assert.Empty(agent.History);
    }

    [Fact]
    public void SendTypedLine_UnavailableAgent_ReturnsFalse()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var folder = temporary.CreateSubdirectory("Sancho");
        NewList(home, provider).Create(provider, folder, provider.PermissionOptions[0]);
        Directory.Delete(folder);
        var agents = NewList(home, provider);
        agents.Load();

        var agent = Assert.Single(agents.Agents);

        Assert.True(agent.IsUnavailable);
        Assert.False(agent.SendTypedLine("!Write-Output hello"));
        Assert.Empty(agent.History);
    }

    [Fact]
    public async Task Delete_WhileAShellCommandRuns_KillsItAndLeavesNoHistoryFile()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            await WhenAsync(agent, () => agent.SendTypedLine("!ping -n 30 127.0.0.1"), () => ShowsReply(agent));

            agents.Delete(agent);

            Assert.Null(agent.RunningShellCommand);
            await Task.Delay(1000, TestContext.Current.CancellationToken);
            Assert.False(File.Exists(home.HistoryPath(agent.Id)));
        }
        finally
        {
            agents.CloseAll();
        }
    }

    // Subscribes before the action, so no Changed is missed; the condition is checked on the thread that raises Changed.
    private static async Task WhenAsync(Agent agent, Action action, Func<bool> condition)
    {
        var done = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Action check = () =>
        {
            if (condition())
            {
                done.TrySetResult();
            }
        };

        agent.Changed += check;
        try
        {
            check();
            action();
            await done.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        }
        finally
        {
            agent.Changed -= check;
        }
    }

    private static bool ShowsReply(Agent agent) =>
        agent.HistoryLines().Any(line => line.Text.StartsWith("Reply from", StringComparison.Ordinal));

    private static AgentList NewList(SanchoHome home, params IProvider[] providers) =>
        new(
            new AgentStore(home), home, providers, new ShellCommandRunner(NullLogger<ShellCommandRunner>.Instance),
            new InlineMainThread(), TimeProvider.System, NullLogger<AgentList>.Instance);
}
