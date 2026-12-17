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

public class NewAgentDialogTests
{
    [Fact]
    public void Start_OneInstalledProvider_StartsAtTheDirectoryStep()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], temporary.CreateSubdirectory("Sancho"));
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        Assert.Equal(NewAgentStep.Directory, dialog.Step);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Start_TwoInstalledProviders_StartsAtTheProviderStep()
    {
        using var temporary = new TemporaryDirectory();
        var claude = new FakeProvider("claude", "Claude Code");
        var codex = new FakeProvider("codex", "Codex");
        var agents = NewList(temporary, claude, codex);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [claude, codex], temporary.CreateSubdirectory("Sancho"));
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        Assert.Equal(NewAgentStep.Provider, dialog.Step);
        Assert.Equal(new[] { "Claude Code", "Codex" }, dialog.Rows);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_EnterThroughEveryStep_CreatesOneAgentWithTheChosenProviderAndCloses()
    {
        using var temporary = new TemporaryDirectory();
        var claude = new FakeProvider("claude", "Claude Code");
        var codex = new FakeProvider("codex", "Codex");
        var agents = NewList(temporary, claude, codex);
        var folder = temporary.CreateSubdirectory("Sancho");
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [claude, codex], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);

        var agent = Assert.Single(agents.Agents);
        Assert.Same(codex, agent.Provider);
        Assert.Equal(folder, agent.Directory);
        Assert.Equal("default", agent.Permission.Id);
        Assert.True(dialog.StopRequested);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_Esc_GoesBackOneStepAtATimeThenCloses()
    {
        using var temporary = new TemporaryDirectory();
        var claude = new FakeProvider("claude", "Claude Code");
        var codex = new FakeProvider("codex", "Codex");
        var agents = NewList(temporary, claude, codex);
        var folder = temporary.CreateSubdirectory("Sancho");
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [claude, codex], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);
        Assert.Equal(NewAgentStep.Permissions, dialog.Step);

        app.Keyboard.RaiseKeyDownEvent(Key.Esc);
        Assert.Equal(NewAgentStep.Directory, dialog.Step);
        Assert.Equal(folder, dialog.CurrentDirectory);

        app.Keyboard.RaiseKeyDownEvent(Key.Esc);
        Assert.Equal(NewAgentStep.Provider, dialog.Step);
        Assert.False(dialog.StopRequested);

        app.Keyboard.RaiseKeyDownEvent(Key.Esc);
        Assert.True(dialog.StopRequested);
        Assert.Empty(agents.Agents);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_EscOnDirectoryWhenProviderStepSkipped_ClosesWithoutCreatingAnAgent()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], temporary.CreateSubdirectory("Sancho"));
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.Keyboard.RaiseKeyDownEvent(Key.Esc);

        Assert.True(dialog.StopRequested);
        Assert.Empty(agents.Agents);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Rows_FolderWithSubfoldersBetaAndAlpha_ListsUseThisDirectoryParentThenSubfoldersByName()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var folder = temporary.CreateSubdirectory("Projects");
        Directory.CreateDirectory(Path.Combine(folder, "beta"));
        Directory.CreateDirectory(Path.Combine(folder, "Alpha"));
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        Assert.Equal(new[] { "Use this directory", "..", "Alpha\\", "beta\\" }, dialog.Rows);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_TypingAl_FiltersToAlphaAndEnterOpensIt()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var folder = temporary.CreateSubdirectory("Projects");
        Directory.CreateDirectory(Path.Combine(folder, "beta"));
        Directory.CreateDirectory(Path.Combine(folder, "Alpha"));
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.Keyboard.RaiseKeyDownEvent(Key.A);
        app.Keyboard.RaiseKeyDownEvent(Key.L);
        Assert.Equal(new[] { "Use this directory", "..", "Alpha\\" }, dialog.Rows);

        app.Keyboard.RaiseKeyDownEvent(Key.Enter);
        Assert.Equal(Path.Combine(folder, "Alpha"), dialog.CurrentDirectory);
        Assert.Equal(NewAgentStep.Directory, dialog.Step);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Paste_FullPathOfAnExistingFolder_OpensIt()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var folder = temporary.CreateSubdirectory("Projects");
        var alpha = temporary.CreateSubdirectory(Path.Combine("Projects", "Alpha"));
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        var filter = dialog.SubViews.OfType<TextField>().Single();

        app.RaisePasteEvent(alpha);

        Assert.Equal(alpha, dialog.CurrentDirectory);
        Assert.Equal(new[] { "Use this directory", ".." }, dialog.Rows);
        Assert.Equal(string.Empty, filter.Text);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_TypingAFullPath_OpensItOnlyOnEnter()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var folder = temporary.CreateSubdirectory("Projects");
        var alpha = temporary.CreateSubdirectory(Path.Combine("Projects", "Alpha"));
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);
        var filter = dialog.SubViews.OfType<TextField>().Single();

        filter.Text = alpha;

        Assert.Equal(new[] { "Use this directory", ".." }, dialog.Rows);
        Assert.Equal(folder, dialog.CurrentDirectory);

        app.Keyboard.RaiseKeyDownEvent(Key.Enter);

        Assert.Equal(alpha, dialog.CurrentDirectory);
        Assert.Equal(NewAgentStep.Directory, dialog.Step);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Paste_TextThatIsNotAPath_FiltersLikeTyping()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var folder = temporary.CreateSubdirectory("Projects");
        Directory.CreateDirectory(Path.Combine(folder, "beta"));
        Directory.CreateDirectory(Path.Combine(folder, "Alpha"));
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);
        var filter = dialog.SubViews.OfType<TextField>().Single();

        app.RaisePasteEvent("al");

        Assert.Equal("al", filter.Text);
        Assert.Equal(new[] { "Use this directory", "..", "Alpha\\" }, dialog.Rows);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_EnterOnParentRow_OpensTheParentFolder()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var folder = temporary.CreateSubdirectory("Projects");
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);

        Assert.Equal(temporary.Path, dialog.CurrentDirectory);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_EnterOnASubfolder_ShowsItInTheHeading()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var folder = temporary.CreateSubdirectory("Projects");
        var alpha = temporary.CreateSubdirectory(Path.Combine("Projects", "Alpha"));
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(200, 50);
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);
        app.LayoutAndDraw(true);

        Assert.Contains($"Directory: {alpha}", app.Driver!.ToString()!);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_RightOnASubfolder_OpensIt()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var folder = temporary.CreateSubdirectory("Projects");
        var alpha = temporary.CreateSubdirectory(Path.Combine("Projects", "Alpha"));
        temporary.CreateSubdirectory(Path.Combine("Projects", "Alpha", "Inner"));
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);
        var filter = dialog.SubViews.OfType<TextField>().Single();

        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.CursorRight);

        Assert.Equal(alpha, dialog.CurrentDirectory);
        Assert.Equal(new[] { "Use this directory", "..", "Inner\\" }, dialog.Rows);
        Assert.Equal(string.Empty, filter.Text);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_Left_GoesToTheParentFolder()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var folder = temporary.CreateSubdirectory("Projects");
        var alpha = temporary.CreateSubdirectory(Path.Combine("Projects", "Alpha"));
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);
        var filter = dialog.SubViews.OfType<TextField>().Single();

        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);
        Assert.Equal(alpha, dialog.CurrentDirectory);

        app.Keyboard.RaiseKeyDownEvent(Key.CursorLeft);

        Assert.Equal(folder, dialog.CurrentDirectory);
        Assert.Equal(string.Empty, filter.Text);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_RightOnUseThisDirectoryOrParent_StaysAndKeepsTheFilterEmpty()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var folder = temporary.CreateSubdirectory("Projects");
        temporary.CreateSubdirectory(Path.Combine("Projects", "Alpha"));
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);
        var filter = dialog.SubViews.OfType<TextField>().Single();

        app.Keyboard.RaiseKeyDownEvent(Key.CursorRight);
        Assert.Equal(folder, dialog.CurrentDirectory);
        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.CursorRight);

        Assert.Equal(folder, dialog.CurrentDirectory);
        Assert.Equal(string.Empty, filter.Text);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_LeftAndRightOnTheProviderStep_DoNotChangeTheStepOrRow()
    {
        using var temporary = new TemporaryDirectory();
        var claude = new FakeProvider("claude", "Claude Code");
        var codex = new FakeProvider("codex", "Codex");
        var agents = NewList(temporary, claude, codex);
        var folder = temporary.CreateSubdirectory("Sancho");
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [claude, codex], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.Keyboard.RaiseKeyDownEvent(Key.CursorRight);
        app.Keyboard.RaiseKeyDownEvent(Key.CursorLeft);

        Assert.Equal(NewAgentStep.Provider, dialog.Step);
        Assert.Equal(new[] { "Claude Code", "Codex" }, dialog.Rows);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_OpenASubfolderThenEnterTwice_CreatesTheAgentInTheSubfolder()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var folder = temporary.CreateSubdirectory("Projects");
        var alpha = temporary.CreateSubdirectory(Path.Combine("Projects", "Alpha"));
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);

        var agent = Assert.Single(agents.Agents);
        Assert.Equal(alpha, agent.Directory);
        Assert.Equal("Alpha", agent.Name);
        Assert.True(dialog.StopRequested);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_EnterOnFolderThatCanNoLongerBeListed_StaysInTheFolderAndShowsTheError()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var folder = temporary.CreateSubdirectory("Projects");
        var gone = temporary.CreateSubdirectory(Path.Combine("Projects", "Gone"));
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(200, 50);
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], folder);
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);
        Directory.Delete(gone);

        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.CursorDown);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);
        app.LayoutAndDraw(true);

        Assert.Equal(folder, dialog.CurrentDirectory);
        Assert.Contains($"Can't open {gone}:", app.Driver!.ToString()!);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_TypingOnTheProviderStep_KeepsTheProviderRows()
    {
        using var temporary = new TemporaryDirectory();
        var claude = new FakeProvider("claude", "Claude Code");
        var codex = new FakeProvider("codex", "Codex");
        var agents = NewList(temporary, claude, codex);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [claude, codex], temporary.CreateSubdirectory("Sancho"));
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.Keyboard.RaiseKeyDownEvent(Key.A);
        app.Keyboard.RaiseKeyDownEvent(Key.L);

        Assert.Equal(NewAgentStep.Provider, dialog.Step);
        Assert.Equal(new[] { "Claude Code", "Codex" }, dialog.Rows);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_TypingAfterEscToTheProviderStep_KeepsTheProviderRows()
    {
        using var temporary = new TemporaryDirectory();
        var claude = new FakeProvider("claude", "Claude Code");
        var codex = new FakeProvider("codex", "Codex");
        var agents = NewList(temporary, claude, codex);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [claude, codex], temporary.CreateSubdirectory("Sancho"));
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);
        app.Keyboard.RaiseKeyDownEvent(Key.Enter);
        app.Keyboard.RaiseKeyDownEvent(Key.Esc);

        app.Keyboard.RaiseKeyDownEvent(Key.A);
        app.Keyboard.RaiseKeyDownEvent(Key.L);

        Assert.Equal(NewAgentStep.Provider, dialog.Step);
        Assert.Equal(new[] { "Claude Code", "Codex" }, dialog.Rows);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Rows_PermissionsStep_ListsEachOptionWithItsLabelPadded()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [provider], temporary.CreateSubdirectory("Sancho"));
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.Keyboard.RaiseKeyDownEvent(Key.Enter);

        Assert.Equal(NewAgentStep.Permissions, dialog.Step);
        Assert.Equal(
            new[] { "Default     Does what it's allowed to.", "Everything  Does everything." },
            dialog.Rows);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_EnterWithNoProviderInstalled_DoesNothing()
    {
        using var temporary = new TemporaryDirectory();
        var agents = NewList(temporary);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [], temporary.CreateSubdirectory("Sancho"));
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.Keyboard.RaiseKeyDownEvent(Key.Enter);

        Assert.Equal(NewAgentStep.Provider, dialog.Step);
        Assert.False(dialog.StopRequested);
        Assert.Empty(agents.Agents);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    [Fact]
    public void Keys_EscWithNoProviderInstalled_ClosesWithoutCreatingAnAgent()
    {
        using var temporary = new TemporaryDirectory();
        var agents = NewList(temporary);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new Window();
        using var dialog = new NewAgentDialog(app, agents, [], temporary.CreateSubdirectory("Sancho"));
        var windowSession = app.Begin(window);
        var dialogSession = app.Begin(dialog);

        app.Keyboard.RaiseKeyDownEvent(Key.Esc);

        Assert.True(dialog.StopRequested);
        Assert.Empty(agents.Agents);

        app.End(dialogSession!);
        app.End(windowSession!);
    }

    private static AgentList NewList(TemporaryDirectory temporary, params IProvider[] providers)
    {
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        return new AgentList(
            new AgentStore(home), home, providers, new ShellCommandRunner(NullLogger<ShellCommandRunner>.Instance),
            new InlineMainThread(), TimeProvider.System, NullLogger<AgentList>.Instance);
    }
}
