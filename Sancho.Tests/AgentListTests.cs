using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Agents;
using Sancho.Audio;
using Sancho.Providers;
using Sancho.Shell;
using Sancho.Storage;

namespace Sancho.Tests;

public class AgentListTests
{
    [Fact]
    public void Create_SecondAgentInTheSameFolder_IsNamedWithANumber()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var folder = temporary.CreateSubdirectory("Sancho");

        var first = agents.Create(provider, folder, provider.PermissionOptions[0]);
        var second = agents.Create(provider, folder, provider.PermissionOptions[0]);

        Assert.Equal("Sancho", first.Name);
        Assert.Equal("Sancho 2", second.Name);
    }

    [Fact]
    public void Create_NewAgent_HearsMeHasOthersMutedAndIsSelected()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);

        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);

        Assert.False(agent.MeMuted);
        Assert.True(agent.OthersMuted);
        Assert.Same(agent, agents.Selected);
    }

    [Fact]
    public void Load_DirectoryDeleted_MarksTheAgentUnavailableWithItsDirectory()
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
        Assert.Equal($"Directory not found: {folder}", agent.UnavailableReason);
    }

    [Fact]
    public void Load_ProviderNotInstalled_MarksTheAgentUnavailableWithItsProvider()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        NewList(home, provider).Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        provider.Installed = false;

        var agents = NewList(home, provider);
        agents.Load();

        var agent = Assert.Single(agents.Agents);
        Assert.True(agent.IsUnavailable);
        Assert.Equal("Fake Provider is not installed", agent.UnavailableReason);
    }

    [Fact]
    public void Load_SavedAgents_ComeBackInOrderWithTheirSettingsAndTheFirstSelected()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var firstId = Guid.NewGuid();
        var secondId = Guid.NewGuid();
        new AgentStore(home).Save(
        [
            new AgentRecord(firstId, "Sancho", "fake", temporary.CreateSubdirectory("Sancho"), "everything", MeMuted: true, OthersMuted: false, ConversationId: "conversation-1"),
            new AgentRecord(secondId, "Notes", "fake", temporary.CreateSubdirectory("Notes"), "default", MeMuted: false, OthersMuted: true, ConversationId: null),
        ]);

        var agents = NewList(home, new FakeProvider());
        agents.Load();

        Assert.Equal(new[] { firstId, secondId }, agents.Agents.Select(agent => agent.Id));
        Assert.Same(agents.Agents[0], agents.Selected);
        Assert.True(agents.Agents[0].MeMuted);
        Assert.Equal("conversation-1", agents.Agents[0].ConversationId);
        Assert.Equal("everything", agents.Agents[0].Permission.Id);
    }

    [Fact]
    public void Load_UnknownProvider_ThrowsInvalidDataException()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        new AgentStore(home).Save(
        [
            new AgentRecord(Guid.NewGuid(), "Sancho", "unknown", temporary.CreateSubdirectory("Sancho"), "default", MeMuted: false, OthersMuted: true, ConversationId: null),
        ]);
        var agents = NewList(home, new FakeProvider());

        var exception = Assert.Throws<InvalidDataException>(() => agents.Load());

        Assert.Equal("Agent Sancho has an unknown provider 'unknown'.", exception.Message);
    }

    [Fact]
    public void Load_UnknownPermission_ThrowsInvalidDataException()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        new AgentStore(home).Save(
        [
            new AgentRecord(Guid.NewGuid(), "Sancho", "fake", temporary.CreateSubdirectory("Sancho"), "nope", MeMuted: false, OthersMuted: true, ConversationId: null),
        ]);
        var agents = NewList(home, new FakeProvider());

        var exception = Assert.Throws<InvalidDataException>(() => agents.Load());

        Assert.Equal("Agent Sancho has an unknown permission 'nope' for Fake Provider.", exception.Message);
    }

    [Fact]
    public void Delete_Agent_DeletesItsHistoryFileAndRemovesItFromAgentsJson()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        Directory.CreateDirectory(Path.Combine(home.Root, "history"));
        File.WriteAllText(home.HistoryPath(agent.Id), "{}");

        agents.Delete(agent);

        Assert.False(File.Exists(home.HistoryPath(agent.Id)));
        Assert.Empty(agents.Agents);
        Assert.Empty(new AgentStore(home).Load());
    }

    [Fact]
    public void Delete_SelectedAgent_SelectsTheAgentThatTakesItsPlace()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var first = agents.Create(provider, temporary.CreateSubdirectory("one"), provider.PermissionOptions[0]);
        var second = agents.Create(provider, temporary.CreateSubdirectory("two"), provider.PermissionOptions[0]);
        var third = agents.Create(provider, temporary.CreateSubdirectory("three"), provider.PermissionOptions[0]);
        agents.Select(second);

        agents.Delete(second);
        Assert.Same(third, agents.Selected);

        agents.Delete(third);
        Assert.Same(first, agents.Selected);

        agents.Delete(first);
        Assert.Null(agents.Selected);
    }

    [Fact]
    public void TryRename_ValidName_SavesTheTrimmedName()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);

        var renamed = agents.TryRename(agent, "  Notes  ", out var error);

        Assert.True(renamed);
        Assert.Null(error);
        Assert.Equal("Notes", agent.Name);
        var reloaded = NewList(home, provider);
        reloaded.Load();
        Assert.Equal("Notes", Assert.Single(reloaded.Agents).Name);
    }

    [Fact]
    public void TryRename_BlankName_IsRefusedAndKeepsTheName()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);

        var renamed = agents.TryRename(agent, "   ", out var error);

        Assert.False(renamed);
        Assert.Equal("Enter a name.", error);
        Assert.Equal("Sancho", agent.Name);
    }

    [Fact]
    public void TryRename_NameOfAnotherAgent_IsRefusedIgnoringCase()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        var notes = agents.Create(provider, temporary.CreateSubdirectory("Notes"), provider.PermissionOptions[0]);

        var renamed = agents.TryRename(notes, " sancho ", out var error);

        Assert.False(renamed);
        Assert.Equal("Another agent is already named sancho.", error);
        Assert.Equal("Notes", notes.Name);
    }

    [Fact]
    public void SelectNext_AtTheLastAgent_StaysOnIt()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        var notes = agents.Create(provider, temporary.CreateSubdirectory("Notes"), provider.PermissionOptions[0]);

        agents.SelectNext();

        Assert.Same(notes, agents.Selected);
    }

    [Fact]
    public void SelectPrevious_AtTheFirstAgent_StaysOnIt()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var sancho = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        agents.Create(provider, temporary.CreateSubdirectory("Notes"), provider.PermissionOptions[0]);

        agents.SelectPrevious();
        agents.SelectPrevious();

        Assert.Same(sancho, agents.Selected);
    }

    [Fact]
    public void HasUnseenOutput_EntryForAnAgentThatIsntSelected_LastsUntilItIsSelected()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var first = agents.Create(provider, temporary.CreateSubdirectory("one"), provider.PermissionOptions[0]);
        var second = agents.Create(provider, temporary.CreateSubdirectory("two"), provider.PermissionOptions[0]);

        first.SendTypedLine("/x");
        Assert.True(first.HasUnseenOutput);

        agents.Select(first);
        Assert.False(first.HasUnseenOutput);

        first.SendTypedLine("/x");
        agents.Select(second);

        Assert.False(first.HasUnseenOutput);
        Assert.False(second.HasUnseenOutput);
    }

    [Fact]
    public async Task WorkingCount_CountsAgentsWithARunningTurn()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var first = agents.Create(provider, temporary.CreateSubdirectory("one"), provider.PermissionOptions[0]);
        var second = agents.Create(provider, temporary.CreateSubdirectory("two"), provider.PermissionOptions[0]);
        try
        {
            Assert.Equal(0, agents.WorkingCount);

            first.SendTypedLine("one");
            await provider.Conversations[0].NextTextAsync();
            Assert.Equal(1, agents.WorkingCount);

            second.SendTypedLine("two");
            await provider.Conversations[1].NextTextAsync();
            Assert.Equal(2, agents.WorkingCount);

            first.Close();
            Assert.Equal(1, agents.WorkingCount);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void ToggleMuted_SavesBothMutesAndRaisesChanged()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        var changes = 0;
        agents.Changed += () => changes++;

        agents.ToggleMuted(agent, Input.Me);
        agents.ToggleMuted(agent, Input.Others);

        Assert.Equal(2, changes);
        Assert.True(agent.MeMuted);
        Assert.False(agent.OthersMuted);
        var reloaded = NewList(home, provider);
        reloaded.Load();
        var saved = Assert.Single(reloaded.Agents);
        Assert.True(saved.MeMuted);
        Assert.False(saved.OthersMuted);
    }

    [Fact]
    public void ToggleMuted_AgentNotInTheList_DoesNothing()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        agents.Delete(agent);
        var changes = 0;
        agents.Changed += () => changes++;

        agents.ToggleMuted(agent, Input.Me);

        Assert.False(agent.MeMuted);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void IsHeard_FollowsTheMutesOfTheAgents()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var first = agents.Create(provider, temporary.CreateSubdirectory("one"), provider.PermissionOptions[0]);
        var second = agents.Create(provider, temporary.CreateSubdirectory("two"), provider.PermissionOptions[0]);

        Assert.True(agents.IsHeard(Input.Me));
        Assert.False(agents.IsHeard(Input.Others));

        agents.ToggleMuted(first, Input.Me);
        Assert.True(agents.IsHeard(Input.Me));

        agents.ToggleMuted(second, Input.Me);
        Assert.False(agents.IsHeard(Input.Me));

        agents.ToggleMuted(first, Input.Others);
        Assert.True(agents.IsHeard(Input.Others));
    }

    [Fact]
    public void IsHeard_UnavailableAgent_HearsNothing()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        new AgentStore(home).Save(
        [
            new AgentRecord(Guid.NewGuid(), "Sancho", "fake", Path.Combine(temporary.Path, "missing"), "default", MeMuted: false, OthersMuted: true, ConversationId: null),
        ]);
        var agents = NewList(home, new FakeProvider());
        agents.Load();

        Assert.True(Assert.Single(agents.Agents).IsUnavailable);
        Assert.False(agents.IsHeard(Input.Me));
    }

    [Fact]
    public void IsHeard_DeletedAgent_HearsNothing()
    {
        using var temporary = new TemporaryDirectory();
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var provider = new FakeProvider();
        var agents = NewList(home, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        Assert.True(agents.IsHeard(Input.Me));

        agents.Delete(agent);

        Assert.False(agents.IsHeard(Input.Me));
    }

    private static AgentList NewList(SanchoHome home, params IProvider[] providers) =>
        new(
            new AgentStore(home), home, providers, new ShellCommandRunner(NullLogger<ShellCommandRunner>.Instance),
            new InlineMainThread(), TimeProvider.System, NullLogger<AgentList>.Instance);
}
