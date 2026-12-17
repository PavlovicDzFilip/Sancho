using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Sancho.Agents;
using Sancho.Audio;
using Sancho.History;
using Sancho.Providers;
using Sancho.Shell;
using Sancho.Speech;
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
    public async Task SendTypedLine_IdleAgent_StartsATurnWithTheInstructionsFirst()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            var taken = agent.SendTypedLine("hello");
            var text = await provider.Conversations.Single().NextTextAsync();

            Assert.True(taken);
            Assert.True(agent.IsWorking);
            Assert.Empty(agent.Queue);
            AssertEvents(
                new HistoryEvent[]
                {
                    new ConversationStarted(default, "conversation-1"),
                    new TurnStarted(default, [new Message(MessageLabel.Typed, "hello")]),
                },
                agent.History);
            Assert.True(File.Exists(home.InstructionsFile));
            var instructions = File.ReadAllText(home.InstructionsFile).ReplaceLineEndings("\n").Trim();
            Assert.Equal($"<sancho-instructions>\n{instructions}\n</sancho-instructions>\n\nMe (typed): hello", text);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task SendTypedLine_InstructionsFileWithCrLf_SendsThemWithLf()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        Directory.CreateDirectory(home.Root);
        File.WriteAllText(home.InstructionsFile, "Line one.\r\nLine two.\r\n");
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agent.SendTypedLine("hello");
            var text = await provider.Conversations.Single().NextTextAsync();

            Assert.Equal("<sancho-instructions>\nLine one.\nLine two.\n</sancho-instructions>\n\nMe (typed): hello", text);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task SendTypedLine_DuringATurn_GoesRightAfterIt()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agent.SendTypedLine("one");
            var conversation = provider.Conversations.Single();
            await conversation.NextTextAsync();

            agent.SendTypedLine("two");
            agent.SendTypedLine("three");
            Assert.Equal(new[] { "Me (typed): two", "Me (typed): three" }, agent.Queue.Select(message => message.LabelledText));
            Assert.False(conversation.HasUnreadText);

            conversation.End();
            var next = await conversation.NextTextAsync();

            Assert.Equal("Me (typed): two\nMe (typed): three", next);
            Assert.Empty(agent.Queue);
            Assert.Single(provider.OpenedWith);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task SendTypedLine_ResumedConversation_SendsNoInstructions()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var firstList = NewList(home, provider);
        var agent = firstList.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agent.SendTypedLine("hello");
            var conversation = provider.Conversations.Single();
            await conversation.NextTextAsync();
            await WhenAsync(agent, () => conversation.End(), () => !agent.IsWorking);
        }
        finally
        {
            firstList.CloseAll();
        }

        var agents = NewList(home, provider);
        agents.Load();
        try
        {
            var resumed = Assert.Single(agents.Agents);
            Assert.Equal("conversation-1", resumed.ConversationId);

            resumed.SendTypedLine("again");
            var text = await provider.Conversations[1].NextTextAsync();

            Assert.Equal(new string?[] { null, "conversation-1" }, provider.OpenedWith);
            Assert.Equal("Me (typed): again", text);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task FailedTurn_IsNotSentAgainAndTheNextTurnResumes()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agent.SendTypedLine("hello");
            var conversation = provider.Conversations.Single();
            await conversation.NextTextAsync();
            await WhenAsync(agent, () => conversation.End(TurnOutcome.Failed, "boom"), () => !agent.IsWorking);

            Assert.Contains(new HistoryLine("boom", HistoryLineStyle.Error), agent.HistoryLines());
            Assert.False(conversation.HasUnreadText);

            agent.SendTypedLine("again");
            var text = await conversation.NextTextAsync();

            Assert.Equal("Me (typed): again", text);
            Assert.Single(provider.OpenedWith);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task ConversationThatCannotBeResumed_IsReplacedByANewOneWithInstructionsFirst()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        NewList(home, provider).Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        var saved = Assert.Single(new AgentStore(home).Load());
        new AgentStore(home).Save([saved with { ConversationId = "old" }]);
        var agents = NewList(home, provider);
        agents.Load();
        var agent = Assert.Single(agents.Agents);
        try
        {
            agent.SendTypedLine("hello");
            var old = provider.Conversations.Single();
            Assert.Equal("Me (typed): hello", await old.NextTextAsync());

            old.CanResume = false;
            await WhenAsync(agent, () => old.End(TurnOutcome.Failed, "No conversation found with session ID: old"), () => !agent.IsWorking);

            Assert.Null(agent.ConversationId);
            Assert.True(old.IsDisposed);
            Assert.Null(Assert.Single(new AgentStore(home).Load()).ConversationId);

            agent.SendTypedLine("again");
            var text = await provider.Conversations[1].NextTextAsync();

            Assert.Equal(new string?[] { "old", null }, provider.OpenedWith);
            Assert.Contains(agent.History, historyEvent => historyEvent is ConversationStarted { ConversationId: "conversation-2" });
            Assert.StartsWith("<sancho-instructions>\n", text);
            Assert.Equal("conversation-2", Assert.Single(new AgentStore(home).Load()).ConversationId);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Turn_RecordsHistoryEventsInOrder()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agent.SendTypedLine("hello");
            var conversation = provider.Conversations.Single();
            await conversation.NextTextAsync();
            await WhenAsync(
                agent,
                () =>
                {
                    conversation.Send(
                        new AgentAnswered(DateTimeOffset.UtcNow, "Two files."),
                        new ToolCallStarted(DateTimeOffset.UtcNow, "t1", "Bash", "ls"),
                        new ToolCallFinished(DateTimeOffset.UtcNow, "t1", true));
                    conversation.End();
                },
                () => !agent.IsWorking);

            HistoryEvent[] expected =
            [
                new ConversationStarted(default, "conversation-1"),
                new TurnStarted(default, [new Message(MessageLabel.Typed, "hello")]),
                new AgentAnswered(default, "Two files."),
                new ToolCallStarted(default, "t1", "Bash", "ls"),
                new ToolCallFinished(default, "t1", true),
                new TurnEnded(default, TurnOutcome.Completed, null),
            ];
            AssertEvents(expected, agent.History);

            var reloaded = NewList(home, provider);
            reloaded.Load();
            AssertEvents(expected, Assert.Single(reloaded.Agents).History);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task SendTypedLine_NewConversation_SavesItsIdBeforeTheTurnEnds()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agent.SendTypedLine("hello");
            await provider.Conversations.Single().NextTextAsync();

            Assert.True(agent.IsWorking);
            Assert.Equal("conversation-1", Assert.Single(new AgentStore(home).Load()).ConversationId);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task SendTypedLine_ConversationNamedDuringTheTurn_RecordsAndSavesItsId()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider { IdKnownAtOpen = false };
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agent.SendTypedLine("hello");
            var conversation = provider.Conversations.Single();
            var text = await conversation.NextTextAsync();

            Assert.StartsWith("<sancho-instructions>\n", text);
            Assert.Null(agent.ConversationId);

            conversation.Id = "thread-1";
            await WhenAsync(
                agent,
                () =>
                {
                    conversation.Send(new AgentAnswered(DateTimeOffset.UtcNow, "Hi."));
                    conversation.End();
                },
                () => !agent.IsWorking);

            HistoryEvent[] expected =
            [
                new TurnStarted(default, [new Message(MessageLabel.Typed, "hello")]),
                new ConversationStarted(default, "thread-1"),
                new AgentAnswered(default, "Hi."),
                new TurnEnded(default, TurnOutcome.Completed, null),
            ];
            AssertEvents(expected, agent.History);
            Assert.Equal("thread-1", agent.ConversationId);

            var reloaded = NewList(home, provider);
            reloaded.Load();
            Assert.Equal("thread-1", Assert.Single(reloaded.Agents).ConversationId);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Stop_DuringATurn_EndsItInterruptedAndTheQueueGoesNext()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agent.SendTypedLine("one");
            var conversation = provider.Conversations.Single();
            await conversation.NextTextAsync();
            agent.SendTypedLine("two");

            agent.Stop();
            var next = await conversation.NextTextAsync();

            Assert.Equal("Me (typed): two", next);
            Assert.Contains(new HistoryLine("(interrupted)", HistoryLineStyle.Dim), agent.HistoryLines());
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task ClearQueue_DuringATurn_NothingGoesNext()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agent.SendTypedLine("one");
            var conversation = provider.Conversations.Single();
            await conversation.NextTextAsync();
            agent.SendTypedLine("two");

            agent.ClearQueue();
            Assert.Empty(agent.Queue);
            await WhenAsync(agent, () => conversation.End(), () => !agent.IsWorking);

            Assert.False(conversation.HasUnreadText);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Close_DuringATurn_RecordsItInterruptedAndDisposesTheConversation()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agent.SendTypedLine("hello");
            var conversation = provider.Conversations.Single();
            await conversation.NextTextAsync();

            agent.Close();

            Assert.False(agent.IsWorking);
            Assert.Equal(TurnOutcome.Interrupted, Assert.IsType<TurnEnded>(agent.History[^1]).Outcome);
            Assert.True(conversation.IsDisposed);
            var reloaded = NewList(home, provider);
            reloaded.Load();
            Assert.Equal(TurnOutcome.Interrupted, Assert.IsType<TurnEnded>(Assert.Single(reloaded.Agents).History[^1]).Outcome);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Delete_DuringATurn_DisposesTheConversationAndDeletesTheHistoryFile()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agent.SendTypedLine("hello");
            var conversation = provider.Conversations.Single();
            await conversation.NextTextAsync();

            agents.Delete(agent);

            Assert.False(agent.IsWorking);
            Assert.True(conversation.IsDisposed);
            Assert.False(File.Exists(home.HistoryPath(agent.Id)));
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void SendTypedLine_ProviderCannotOpen_RecordsAFailedTurn()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider { OpenFailure = new NotSupportedException("Sancho can't talk to Fake Provider yet.") };
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            Assert.True(agent.SendTypedLine("hello"));

            Assert.False(agent.IsWorking);
            AssertEvents(
                new HistoryEvent[]
                {
                    new TurnStarted(default, [new Message(MessageLabel.Typed, "hello")]),
                    new TurnEnded(default, TurnOutcome.Failed, "Sancho can't talk to Fake Provider yet."),
                },
                agent.History);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task WorkingFor_CountsFromTheStartOfTheTurn()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var agents = NewList(home, time, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            Assert.Null(agent.WorkingFor);

            agent.SendTypedLine("hello");
            var conversation = provider.Conversations.Single();
            await conversation.NextTextAsync();
            Assert.Equal(TimeSpan.Zero, agent.WorkingFor);

            time.Advance(TimeSpan.FromSeconds(75));
            Assert.Equal(TimeSpan.FromSeconds(75), agent.WorkingFor);

            await WhenAsync(agent, () => conversation.End(), () => !agent.IsWorking);
            Assert.Null(agent.WorkingFor);
        }
        finally
        {
            agents.CloseAll();
        }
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

    [Fact]
    public void Speech_MidUtterance_NoTurnStartsEvenAfterTenSeconds()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var agents = NewList(home, time, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            var start = time.GetTimestamp();
            agents.OnSpeechStarted(Input.Me);
            agents.Route(new Utterance(Input.Me, start, time.GetTimestamp(), "hello"));

            Assert.False(agent.IsWorking);
            Assert.Equal("Me: hello", Assert.Single(agent.Queue).LabelledText);

            time.Advance(TimeSpan.FromSeconds(10));

            Assert.False(agent.IsWorking);
            Assert.Equal("Me: hello", Assert.Single(agent.Queue).LabelledText);
            Assert.Empty(provider.Conversations);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Speech_FourSecondsAfterTheLastUtteranceEnded_TurnStartsWithTheSpeechMessage()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var agents = NewList(home, time, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            var start = time.GetTimestamp();
            agents.OnSpeechStarted(Input.Me);
            time.Advance(TimeSpan.FromSeconds(1));
            var end = time.GetTimestamp();
            agents.OnSpeechEnded(Input.Me, end);
            agents.Route(new Utterance(Input.Me, start, end, "hello"));

            time.Advance(TimeSpan.FromSeconds(3) + TimeSpan.FromMilliseconds(999));

            Assert.False(agent.IsWorking);
            Assert.Single(agent.Queue);
            Assert.Empty(provider.Conversations);

            time.Advance(TimeSpan.FromMilliseconds(1));

            Assert.True(agent.IsWorking);
            var text = await provider.Conversations.Single().NextTextAsync();
            Assert.EndsWith("Me: hello", text);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Speech_DecodedAfterSpeechEnded_WaitsForTheFullQuietTime()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var agents = NewList(home, time, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            var start = time.GetTimestamp();
            agents.OnSpeechStarted(Input.Me);
            time.Advance(TimeSpan.FromSeconds(1));
            var end = time.GetTimestamp();
            agents.OnSpeechEnded(Input.Me, end);

            time.Advance(TimeSpan.FromSeconds(2));
            agents.Route(new Utterance(Input.Me, start, end, "hello"));
            Assert.False(agent.IsWorking);
            Assert.Single(agent.Queue);

            time.Advance(TimeSpan.FromSeconds(1) + TimeSpan.FromMilliseconds(999));
            Assert.False(agent.IsWorking);
            Assert.Single(agent.Queue);
            Assert.Empty(provider.Conversations);

            time.Advance(TimeSpan.FromMilliseconds(1));

            Assert.True(agent.IsWorking);
            Assert.EndsWith("Me: hello", await provider.Conversations.Single().NextTextAsync());
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Speech_MutingTheSpeakingInput_StartsTheWaitingTurnAtOnce()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var agents = NewList(home, time, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            var start = time.GetTimestamp();
            agents.OnSpeechStarted(Input.Me);
            time.Advance(TimeSpan.FromSeconds(1));
            var end = time.GetTimestamp();
            agents.OnSpeechEnded(Input.Me, end);
            agents.Route(new Utterance(Input.Me, start, end, "hello"));
            Assert.False(agent.IsWorking);

            agents.ToggleMuted(agent, Input.Me);

            Assert.True(agent.IsWorking);
            var conversation = provider.Conversations.Single();
            Assert.EndsWith("Me: hello", await conversation.NextTextAsync());
            time.Advance(TimeSpan.FromSeconds(10));
            Assert.False(conversation.HasUnreadText);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Speech_OthersMutedSpeaking_DoesNotHoldBackATurn()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var agents = NewList(home, time, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agents.OnSpeechStarted(Input.Others);
            var at = time.GetTimestamp();
            agents.Route(new Utterance(Input.Me, at, at, "hello"));

            Assert.True(agent.IsWorking);
            Assert.EndsWith("Me: hello", await provider.Conversations.Single().NextTextAsync());
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Speech_TypedMessageWhileSomeoneIsSpeaking_StartsTurnAtOnce()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var agents = NewList(home, time, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agents.OnSpeechStarted(Input.Me);

            agent.SendTypedLine("hello");

            Assert.True(agent.IsWorking);
            Assert.EndsWith("Me (typed): hello", await provider.Conversations.Single().NextTextAsync());
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Speech_TurnEndingWhileTalking_WaitsForFourSecondsOfQuiet()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var agents = NewList(home, time, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agent.SendTypedLine("one");
            var conversation = provider.Conversations.Single();
            await conversation.NextTextAsync();

            agents.OnSpeechStarted(Input.Me);
            var start = time.GetTimestamp();
            time.Advance(TimeSpan.FromSeconds(1));
            var end = time.GetTimestamp();
            agents.OnSpeechEnded(Input.Me, end);
            agent.ReceiveUtterance(new Utterance(Input.Me, start, end, "two"));
            Assert.True(agent.IsWorking);
            Assert.Single(agent.Queue);

            time.Advance(TimeSpan.FromSeconds(1));
            await WhenAsync(agent, () => conversation.End(), () => !agent.IsWorking);
            Assert.False(conversation.HasUnreadText);
            Assert.Equal("Me: two", Assert.Single(agent.Queue).LabelledText);

            time.Advance(TimeSpan.FromSeconds(2) + TimeSpan.FromMilliseconds(999));
            Assert.False(agent.IsWorking);
            Assert.False(conversation.HasUnreadText);

            time.Advance(TimeSpan.FromMilliseconds(1));

            Assert.True(agent.IsWorking);
            Assert.Equal("Me: two", await conversation.NextTextAsync());
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Speech_OnlyOthersUtterancesInMeetingMode_StartsTurnAtOnce()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var agents = NewList(home, time, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agents.ToggleMuted(agent, Input.Others);
            Assert.True(agent.InMeetingMode);
            time.Advance(TimeSpan.FromSeconds(1));
            var start = time.GetTimestamp();
            agents.OnSpeechStarted(Input.Others);
            time.Advance(TimeSpan.FromSeconds(1));
            var end = time.GetTimestamp();
            agents.OnSpeechEnded(Input.Others, end);
            agents.Route(new Utterance(Input.Others, start, end, "yes"));

            Assert.True(agent.IsWorking);
            Assert.Empty(agent.Queue);
            Assert.EndsWith("Others: yes", await provider.Conversations.Single().NextTextAsync());
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void Speech_StartingToSpeakDuringTheQuietWait_HoldsBackTheTurn()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var agents = NewList(home, time, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            var start = time.GetTimestamp();
            agents.OnSpeechStarted(Input.Me);
            time.Advance(TimeSpan.FromSeconds(1));
            var end = time.GetTimestamp();
            agents.OnSpeechEnded(Input.Me, end);
            agents.Route(new Utterance(Input.Me, start, end, "hello"));

            time.Advance(TimeSpan.FromSeconds(2));
            agents.OnSpeechStarted(Input.Me);
            time.Advance(TimeSpan.FromSeconds(10));

            Assert.False(agent.IsWorking);
            Assert.Equal("Me: hello", Assert.Single(agent.Queue).LabelledText);
            Assert.Empty(provider.Conversations);

            agents.OnSpeechEnded(Input.Me, time.GetTimestamp());
            time.Advance(TimeSpan.FromSeconds(3) + TimeSpan.FromMilliseconds(999));
            Assert.False(agent.IsWorking);

            time.Advance(TimeSpan.FromMilliseconds(1));
            Assert.True(agent.IsWorking);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Speech_OthersSpeaking_DoesNotHoldBackAQueuedMeUtterance()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var agents = NewList(home, time, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            var start = time.GetTimestamp();
            agents.OnSpeechStarted(Input.Me);
            time.Advance(TimeSpan.FromSeconds(1));
            var end = time.GetTimestamp();
            agents.OnSpeechEnded(Input.Me, end);
            agents.Route(new Utterance(Input.Me, start, end, "hello"));
            Assert.False(agent.IsWorking);
            Assert.Single(agent.Queue);

            agents.OnSpeechStarted(Input.Others);
            time.Advance(TimeSpan.FromSeconds(3) + TimeSpan.FromMilliseconds(999));
            Assert.False(agent.IsWorking);
            Assert.Single(agent.Queue);

            time.Advance(TimeSpan.FromMilliseconds(1));

            Assert.True(agent.IsWorking);
            Assert.Empty(agent.Queue);
            Assert.EndsWith("Me: hello", await provider.Conversations.Single().NextTextAsync());
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Speech_OthersSpeakingWhileMeIsQuiet_OthersUtteranceStartsTurnAtOnce()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var agents = NewList(home, time, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agents.ToggleMuted(agent, Input.Others);
            Assert.True(agent.InMeetingMode);
            time.Advance(TimeSpan.FromSeconds(1));
            var start = time.GetTimestamp();
            agents.OnSpeechStarted(Input.Others);
            time.Advance(TimeSpan.FromSeconds(1));
            var end = time.GetTimestamp();

            // Others speaks again within the pause, so the Utterance is cut before the VAD reports its end; the recognizer still
            // says speech but the Utterance has ended, and the Agent is quiet, so the Turn starts at once.
            agents.Route(new Utterance(Input.Others, start, end, "yes"));

            Assert.True(agent.IsWorking);
            Assert.EndsWith("Others: yes", await provider.Conversations.Single().NextTextAsync());
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Speech_MeMidUtterance_OthersUtteranceWaitsForMe()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        var agents = NewList(home, time, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        try
        {
            agents.ToggleMuted(agent, Input.Others);
            Assert.True(agent.InMeetingMode);
            time.Advance(TimeSpan.FromSeconds(1));
            var othersStart = time.GetTimestamp();
            agents.OnSpeechStarted(Input.Me);
            time.Advance(TimeSpan.FromSeconds(1));
            var othersEnd = time.GetTimestamp();
            agents.Route(new Utterance(Input.Others, othersStart, othersEnd, "yes"));

            Assert.False(agent.IsWorking);
            Assert.Equal("Others: yes", Assert.Single(agent.Queue).LabelledText);

            time.Advance(TimeSpan.FromSeconds(1));
            var meEnd = time.GetTimestamp();
            agents.OnSpeechEnded(Input.Me, meEnd);
            time.Advance(TimeSpan.FromSeconds(3) + TimeSpan.FromMilliseconds(999));
            Assert.False(agent.IsWorking);
            Assert.Single(agent.Queue);

            time.Advance(TimeSpan.FromMilliseconds(1));

            Assert.True(agent.IsWorking);
            Assert.EndsWith("Others: yes", await provider.Conversations.Single().NextTextAsync());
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

    // The events without their timestamps, so a test compares what happened and in what order.
    private static List<HistoryEvent> WithoutTimestamps(IEnumerable<HistoryEvent> events) =>
        events.Select(historyEvent => historyEvent with { Timestamp = default }).ToList();

    // Assert.Equivalent ignores order, so the event types are compared in order first, then each event.
    private static void AssertEvents(IReadOnlyList<HistoryEvent> expected, IEnumerable<HistoryEvent> actual)
    {
        var actualEvents = WithoutTimestamps(actual);
        Assert.Equal(
            expected.Select(historyEvent => historyEvent.GetType()),
            actualEvents.Select(historyEvent => historyEvent.GetType()));
        for (var i = 0; i < expected.Count; i++)
        {
            Assert.Equivalent(expected[i], actualEvents[i], strict: true);
        }
    }

    private static AgentList NewList(SanchoHome home, params IProvider[] providers) => NewList(home, TimeProvider.System, providers);

    private static AgentList NewList(SanchoHome home, TimeProvider time, params IProvider[] providers) =>
        new(
            new AgentStore(home), home, providers, new ShellCommandRunner(NullLogger<ShellCommandRunner>.Instance),
            new InlineMainThread(), time, NullLogger<AgentList>.Instance);
}
