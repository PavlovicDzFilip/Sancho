using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Agents;
using Sancho.Providers;
using Sancho.Shell;
using Sancho.Storage;
using Sancho.UI;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Time;
using Terminal.Gui.Views;

namespace Sancho.Tests;

public class RenameAgentDialogTests
{
    [Fact]
    public void Open_AgentSancho_FieldHoldsItsName()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new RenameAgentDialog(app, agents, agent);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        Assert.Equal("Sancho", FieldOf(dialog).Text);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_EnterWithANewName_RenamesTheAgentAndCloses()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new RenameAgentDialog(app, agents, agent);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        FieldOf(dialog).Text = "Notes";
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);

        Assert.True(dialog.StopRequested);
        Assert.Equal("Notes", agent.Name);
        Assert.Equal("Notes", Assert.Single(new AgentStore(HomeIn(temporary)).Load()).Name);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_EnterWithAnotherAgentsName_ShowsTheErrorAndStaysOpen()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        var notes = agents.Create(provider, temporary.CreateSubdirectory("Notes"), provider.PermissionOptions[0]);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        using var window = new Window();
        using var dialog = new RenameAgentDialog(app, agents, notes);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        FieldOf(dialog).Text = "Sancho";
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);
        app.LayoutAndDraw(true);

        Assert.False(dialog.StopRequested);
        Assert.Equal("Notes", notes.Name);
        Assert.Contains("Another agent is already named Sancho.", app.Driver!.ToString()!);
        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_Esc_ClosesWithoutRenaming()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new RenameAgentDialog(app, agents, agent);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        FieldOf(dialog).Text = "Notes";
        app.Keyboard.RaiseKeyDownEvent(Key.Esc);

        Assert.True(dialog.StopRequested);
        Assert.Equal("Sancho", agent.Name);
        app.End(dialogSession!);
        app.End(windowSession!);
    }

    private static AgentList NewList(TemporaryDirectory temporary, params IProvider[] providers)
    {
        var home = HomeIn(temporary);
        return new AgentList(
            new AgentStore(home), home, providers, new ShellCommandRunner(NullLogger<ShellCommandRunner>.Instance),
            new InlineMainThread(), TimeProvider.System, NullLogger<AgentList>.Instance);
    }

    private static SanchoHome HomeIn(TemporaryDirectory temporary) => new(Path.Combine(temporary.Path, "home"));

    private static TextField FieldOf(Dialog dialog) => dialog.SubViews.OfType<TextField>().Single();
}
