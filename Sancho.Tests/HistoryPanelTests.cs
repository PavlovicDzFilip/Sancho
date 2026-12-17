using System.Drawing;
using Microsoft.Extensions.Logging.Abstractions;
using Sancho.Agents;
using Sancho.History;
using Sancho.Providers;
using Sancho.Shell;
using Sancho.Storage;
using Sancho.UI;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.Testing;
using Terminal.Gui.Time;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Color = Terminal.Gui.Drawing.Color;

namespace Sancho.Tests;

public class HistoryPanelTests
{
    [Fact]
    public void Wrap_LineLongerThanTheWidth_WrapsAtASpace()
    {
        var rows = HistoryPanel.Wrap([new HistoryLine("one two three four", HistoryLineStyle.Normal)], 9);

        Assert.Equal(new[] { "one two", "three", "four" }, rows.Select(row => row.Text));
    }

    [Fact]
    public void Wrap_LongWord_IsCutAtTheWidth()
    {
        var rows = HistoryPanel.Wrap([new HistoryLine("abcdefghijkl", HistoryLineStyle.Normal)], 5);

        Assert.Equal(new[] { "abcde", "fghij", "kl" }, rows.Select(row => row.Text));
    }

    [Fact]
    public void Wrap_EmptyLine_GivesOneEmptyRow()
    {
        var rows = HistoryPanel.Wrap([new HistoryLine("", HistoryLineStyle.Dim)], 10);

        Assert.Equal(new HistoryLine("", HistoryLineStyle.Dim), Assert.Single(rows));
    }

    [Fact]
    public void Wrap_Tab_BecomesFourSpaces()
    {
        var rows = HistoryPanel.Wrap([new HistoryLine("a\tb", HistoryLineStyle.Normal)], 20);

        Assert.Equal("a    b", Assert.Single(rows).Text);
    }

    [Fact]
    public void Wrap_LineWithAStyle_KeepsTheStyleOnEveryRow()
    {
        var rows = HistoryPanel.Wrap([new HistoryLine("one two three four", HistoryLineStyle.Error)], 9);

        Assert.Equal(3, rows.Count);
        Assert.All(rows, row => Assert.Equal(HistoryLineStyle.Error, row.Style));
    }

    [Fact]
    public void Draw_UnavailableAgent_ShowsTheReasonInRed()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var folder = temporary.CreateSubdirectory("Gone");
        NewList(temporary, provider).Create(provider, folder, provider.PermissionOptions[0]);
        Directory.Delete(folder);
        var agents = NewList(temporary, provider);
        agents.Load();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(60, 12);
        using var window = NewWindow(agents);
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        var shown = ScreenShows(app, "Directory not found:");
        var red = IsRedText(app, "Directory not found:");
        app.End(session!);

        Assert.True(shown, "The reason isn't shown.");
        Assert.True(red, "The reason isn't red.");
    }

    [Fact]
    public void Draw_ParticipantsAnswersAndToolCalls_HaveTheirColours()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        var now = DateTimeOffset.UtcNow;
        WriteHistory(temporary, agent,
        [
            new TurnStarted(now, [new Message(MessageLabel.Typed, "hello"), new Message(MessageLabel.Others, "hi")]),
            new ToolCallStarted(now, "t1", "Bash", "ls"),
            new ToolCallFinished(now, "t1", true),
            new AgentAnswered(now, "Hello."),
            new TurnEnded(now, TurnOutcome.Completed, null),
        ]);
        var loaded = NewList(temporary, provider);
        loaded.Load();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(60, 12);
        using var window = NewWindow(loaded);
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        var typed = FirstCellForeground(app, "Me (typed): hello");
        var others = FirstCellForeground(app, "Others: hi");
        var tool = FirstCellForeground(app, "⚙ Bash");
        var answer = FirstCellForeground(app, "Hello.");
        app.End(session!);

        Assert.Equal(new Color(ColorName16.Cyan), typed);
        Assert.Equal(new Color(ColorName16.Magenta), others);
        Assert.Equal(new Color(ColorName16.DarkGray), tool);
        Assert.Equal(new Color(StandardColor.Orange), answer);
    }

    [Fact]
    public void Draw_MoreLinesThanFit_ShowsTheNewestLine()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewListWithHistory(temporary, provider, "command", 30);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(60, 12);
        using var window = NewWindow(agents);
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        var shown = ScreenShows(app, "! command 30");
        app.End(session!);

        Assert.True(shown, "The newest line isn't visible.");
    }

    [Fact]
    public void ScrollUp_MoreLinesThanFit_HidesTheNewestLineAndShowsAnOlderOne()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewListWithHistory(temporary, provider, "command", 30);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(60, 12);
        using var window = NewWindow(agents);
        var history = window.SubViews.OfType<HistoryPanel>().Single();
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        var newestShownAtStart = ScreenShows(app, "! command 30");
        history.ScrollUp();
        app.LayoutAndDraw(true);
        var newestHidden = !ScreenShows(app, "! command 30");
        var olderShown = ScreenShows(app, "! command 21");
        app.End(session!);

        Assert.True(newestShownAtStart, "The newest line isn't visible before scrolling.");
        Assert.True(newestHidden, "The newest line is still visible after scrolling up.");
        Assert.True(olderShown, "An older line isn't visible after scrolling up.");
    }

    [Fact]
    public void WheelUp_MoreLinesThanFit_HidesTheNewestLineAndShowsAnOlderOne()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewListWithHistory(temporary, provider, "command", 30);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(60, 12);
        using var window = NewWindow(agents);
        var history = window.SubViews.OfType<HistoryPanel>().Single();
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        var newestShownAtStart = ScreenShows(app, "! command 30");
        var viewport = history.ViewportToScreen();
        var centre = new Point(viewport.X + viewport.Width / 2, viewport.Y + viewport.Height / 2);
        app.InjectMouse(new Mouse { ScreenPosition = centre, Flags = MouseFlags.WheeledUp });
        app.LayoutAndDraw(true);
        var newestHidden = !ScreenShows(app, "! command 30");
        var olderShown = ScreenShows(app, "! command 21");
        app.End(session!);

        Assert.True(newestShownAtStart, "The newest line isn't visible before scrolling.");
        Assert.True(newestHidden, "The newest line is still visible after wheeling up.");
        Assert.True(olderShown, "An older line isn't visible after wheeling up.");
    }

    [Fact]
    public void WheelDown_AfterWheelUp_ShowsTheNewestLineAgain()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewListWithHistory(temporary, provider, "command", 30);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(60, 12);
        using var window = NewWindow(agents);
        var history = window.SubViews.OfType<HistoryPanel>().Single();
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        var viewport = history.ViewportToScreen();
        var centre = new Point(viewport.X + viewport.Width / 2, viewport.Y + viewport.Height / 2);
        app.InjectMouse(new Mouse { ScreenPosition = centre, Flags = MouseFlags.WheeledUp });
        app.LayoutAndDraw(true);
        var hiddenAfterWheelUp = !ScreenShows(app, "! command 30");
        app.InjectMouse(new Mouse { ScreenPosition = centre, Flags = MouseFlags.WheeledDown });
        app.LayoutAndDraw(true);
        var shownAfterWheelDown = ScreenShows(app, "! command 30");
        app.End(session!);

        Assert.True(hiddenAfterWheelUp, "The newest line is still visible after wheeling up.");
        Assert.True(shownAfterWheelDown, "The newest line isn't visible after wheeling down.");
    }

    [Fact]
    public void Changed_WhileScrolledUp_DoesNotMoveTheView()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewListWithHistory(temporary, provider, "command", 30);
        var agent = agents.Agents.Single();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(60, 12);
        using var window = NewWindow(agents);
        var history = window.SubViews.OfType<HistoryPanel>().Single();
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        history.ScrollUp();
        app.LayoutAndDraw(true);
        var before = app.Driver!.ToString()!;
        var noticeAdded = agent.SendTypedLine("/x");
        app.LayoutAndDraw(true);
        var after = app.Driver!.ToString()!;
        app.End(session!);

        Assert.Contains("! command 21", before);
        Assert.True(noticeAdded, "The line wasn't taken.");
        Assert.Equal(before, after);
    }

    [Fact]
    public void JumpToNewest_AfterScrollingUp_ShowsTheNewestLine()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewListWithHistory(temporary, provider, "command", 30);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(60, 12);
        using var window = NewWindow(agents);
        var history = window.SubViews.OfType<HistoryPanel>().Single();
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        history.ScrollUp();
        app.LayoutAndDraw(true);
        var hiddenAfterScrollingUp = !ScreenShows(app, "! command 30");
        history.JumpToNewest();
        app.LayoutAndDraw(true);
        var shown = ScreenShows(app, "! command 30");
        app.End(session!);

        Assert.True(hiddenAfterScrollingUp, "The newest line is still visible after scrolling up.");
        Assert.True(shown, "JumpToNewest didn't show the newest line.");
    }

    [Fact]
    public void Select_WhileScrolledUp_ShowsTheNewestLinesOfTheNewAgent()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var saved = NewList(temporary, provider);
        var alpha = saved.Create(provider, temporary.CreateSubdirectory("Alpha"), provider.PermissionOptions[0]);
        var beta = saved.Create(provider, temporary.CreateSubdirectory("Beta"), provider.PermissionOptions[0]);
        WriteShellCommands(temporary, alpha, "alpha", 30);
        WriteShellCommands(temporary, beta, "beta", 30);
        var agents = NewList(temporary, provider);
        agents.Load();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(60, 12);
        using var window = NewWindow(agents);
        var history = window.SubViews.OfType<HistoryPanel>().Single();
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        history.ScrollUp();
        app.LayoutAndDraw(true);
        var newestOfFirstHidden = !ScreenShows(app, "alpha 30");
        agents.Select(agents.Agents[1]);
        app.LayoutAndDraw(true);
        var newestOfSecondShown = ScreenShows(app, "beta 30");
        var firstAgentGone = !ScreenShows(app, "alpha");
        app.End(session!);

        Assert.True(newestOfFirstHidden, "The first Agent's newest line is still visible after scrolling up.");
        Assert.True(newestOfSecondShown, "Selecting another Agent didn't show its newest line.");
        Assert.True(firstAgentGone, "The first Agent's History is still shown.");
    }

    [Fact]
    public void Title_SelectedAgent_ShowsItsDirectory()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        agents.Create(provider, @"C:\dev\Sancho", provider.PermissionOptions[0]);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(60, 12);
        using var window = NewWindow(agents);
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        var shown = ScreenShows(app, @"History · C:\dev\Sancho");
        app.End(session!);

        Assert.True(shown, "The title doesn't show the Selected Agent's directory.");
    }

    [Fact]
    public void Title_AnotherAgentSelected_ShowsItsDirectory()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var alpha = agents.Create(provider, @"C:\dev\Alpha", provider.PermissionOptions[0]);
        var beta = agents.Create(provider, @"C:\dev\Beta", provider.PermissionOptions[0]);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(60, 12);
        using var window = NewWindow(agents);
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        agents.Select(alpha);
        app.LayoutAndDraw(true);
        var alphaShown = ScreenShows(app, @"History · C:\dev\Alpha");
        var alphaHidesBeta = !ScreenShows(app, @"C:\dev\Beta");
        agents.Select(beta);
        app.LayoutAndDraw(true);
        var betaShown = ScreenShows(app, @"History · C:\dev\Beta");
        var betaHidesAlpha = !ScreenShows(app, @"C:\dev\Alpha");
        app.End(session!);

        Assert.True(alphaShown, "The title doesn't show the first Agent's directory.");
        Assert.True(alphaHidesBeta, "The title shows the second Agent's directory while the first is selected.");
        Assert.True(betaShown, "The title doesn't show the second Agent's directory.");
        Assert.True(betaHidesAlpha, "The title shows the first Agent's directory while the second is selected.");
    }

    [Fact]
    public void Title_NoAgent_IsHistory()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(60, 12);
        using var window = NewWindow(agents);
        var history = window.SubViews.OfType<HistoryPanel>().Single();
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        var emptyTitle = history.Title;
        var emptyShown = ScreenShows(app, "History");
        var emptyHasNoDot = !ScreenShows(app, "·");
        var agent = agents.Create(provider, @"C:\dev\Sancho", provider.PermissionOptions[0]);
        app.LayoutAndDraw(true);
        var createdTitle = history.Title;
        var createdShown = ScreenShows(app, @"History · C:\dev\Sancho");
        agents.Delete(agent);
        app.LayoutAndDraw(true);
        var deletedTitle = history.Title;
        var deletedHasNoDot = !ScreenShows(app, "·");
        app.End(session!);

        Assert.Equal("History", emptyTitle);
        Assert.True(emptyShown, "The title isn't shown with no Agent.");
        Assert.True(emptyHasNoDot, "The title shows a directory with no Agent.");
        Assert.Equal(@"History · C:\dev\Sancho", createdTitle);
        Assert.True(createdShown, "The new Agent's directory isn't shown in the title.");
        Assert.Equal("History", deletedTitle);
        Assert.True(deletedHasNoDot, "The title still shows a directory after the Agent is deleted.");
    }

    [Fact]
    public void Title_UnavailableAgent_ShowsItsDirectory()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var directory = temporary.CreateSubdirectory("Gone");
        NewList(temporary, provider).Create(provider, directory, provider.PermissionOptions[0]);
        Directory.Delete(directory);
        var agents = NewList(temporary, provider);
        agents.Load();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(200, 12);
        using var window = NewWindow(agents);
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        var shown = ScreenShows(app, $"History · {directory}");
        app.End(session!);

        Assert.True(shown, "The title doesn't show the unavailable Agent's directory.");
    }

    [Fact]
    public void Title_DirectoryWiderThanThePanel_IsCutFromTheLeft()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        agents.Create(provider, @"C:\dev\Sancho", provider.PermissionOptions[0]);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(27, 12);
        using var window = NewWindow(agents);
        var history = window.SubViews.OfType<HistoryPanel>().Single();
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        var wholeTitle = history.Title;
        var wholeShown = ScreenShows(app, @"History · C:\dev\Sancho");
        app.Driver!.SetScreenSize(26, 12);
        app.LayoutAndDraw(true);
        var cutTitle = history.Title;
        var cutShown = ScreenShows(app, @"History · …\dev\Sancho");
        var cutHidesRoot = !ScreenShows(app, @"C:\dev");
        app.Driver!.SetScreenSize(27, 12);
        app.LayoutAndDraw(true);
        var backTitle = history.Title;
        var backShown = ScreenShows(app, @"History · C:\dev\Sancho");
        app.End(session!);

        Assert.Equal(@"History · C:\dev\Sancho", wholeTitle);
        Assert.True(wholeShown, "The title isn't whole at width 27.");
        Assert.Equal(@"History · …\dev\Sancho", cutTitle);
        Assert.True(cutShown, "The title isn't cut from the left at width 26.");
        Assert.True(cutHidesRoot, "The cut title still shows the start of the directory.");
        Assert.Equal(@"History · C:\dev\Sancho", backTitle);
        Assert.True(backShown, "The title isn't whole again at width 27.");
    }

    [Fact]
    public void Title_DirectoryWithUnderscore_ShowsTheUnderscore()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        agents.Create(provider, @"C:\dev\my_project", provider.PermissionOptions[0]);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(60, 12);
        using var window = NewWindow(agents);
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        var shown = ScreenShows(app, @"History · C:\dev\my_project");
        app.End(session!);

        Assert.True(shown, "The title doesn't show the underscore in the directory.");
    }

    [Fact]
    public void TitleFor_DirectoryWithWideCharacters_IsCutByColumns()
    {
        var whole = HistoryPanel.TitleFor(@"C:\dev\日本語", 27);
        var cut = HistoryPanel.TitleFor(@"C:\dev\日本語", 26);

        Assert.Equal(@"History · C:\dev\日本語", whole);
        Assert.Equal(@"History · …\dev\日本語", cut);
    }

    [Fact]
    public void TitleFor_PanelTooNarrowForTheLabel_KeepsTheLabelAndTheEllipsis()
    {
        var narrow = HistoryPanel.TitleFor(@"C:\dev\Sancho", 8);
        var unknownWidth = HistoryPanel.TitleFor(@"C:\dev\Sancho", 0);
        var noAgent = HistoryPanel.TitleFor(null, 80);

        Assert.Equal("History · …", narrow);
        Assert.Equal(@"History · C:\dev\Sancho", unknownWidth);
        Assert.Equal("History", noAgent);
    }

    // A window that holds only a HistoryPanel, filling the screen.
    private static Window NewWindow(AgentList agents)
    {
        var window = new Window { BorderStyle = LineStyle.None };
        window.Add(new HistoryPanel(agents) { Width = Dim.Fill(), Height = Dim.Fill() });
        return window;
    }

    // A list loaded from disk, with one Agent in a folder named Sancho whose History holds the Shell commands "<prefix> 01" to "<prefix> <count>".
    private static AgentList NewListWithHistory(TemporaryDirectory temporary, IProvider provider, string prefix, int count)
    {
        var agents = NewList(temporary, provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        WriteShellCommands(temporary, agent, prefix, count);
        var loaded = NewList(temporary, provider);
        loaded.Load();
        return loaded;
    }

    private static void WriteShellCommands(TemporaryDirectory temporary, Agent agent, string prefix, int count)
    {
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var history = new HistoryFile(home.HistoryPath(agent.Id));
        for (var number = 1; number <= count; number++)
        {
            history.Append(new ShellCommandRan(DateTimeOffset.UtcNow, $"{prefix} {number:D2}", "", 0, 0));
        }
    }

    private static void WriteHistory(TemporaryDirectory temporary, Agent agent, IEnumerable<HistoryEvent> events)
    {
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var history = new HistoryFile(home.HistoryPath(agent.Id));
        foreach (var historyEvent in events)
        {
            history.Append(historyEvent);
        }
    }

    private static AgentList NewList(TemporaryDirectory temporary, params IProvider[] providers)
    {
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        return new AgentList(
            new AgentStore(home), home, providers, new ShellCommandRunner(NullLogger<ShellCommandRunner>.Instance),
            new InlineMainThread(), TimeProvider.System, NullLogger<AgentList>.Instance);
    }

    private static bool ScreenShows(IApplication app, string text) =>
        app.Driver!.ToString()!.Contains(text, StringComparison.Ordinal);

    private static bool IsRedText(IApplication app, string text) =>
        FirstCellForeground(app, text) is { } foreground && foreground.Equals(new Color(ColorName16.Red));

    // The foreground of the first cell of the row that shows the text, or null when no row does.
    private static Color? FirstCellForeground(IApplication app, string text)
    {
        var lines = app.Driver!.ToString()!.Split('\n');
        var row = Array.FindIndex(lines, line => line.Contains(text, StringComparison.Ordinal));
        if (row < 0)
        {
            return null;
        }

        var column = lines[row].IndexOf(text, StringComparison.Ordinal);
        return app.Driver!.Contents![row, column].Attribute?.Foreground;
    }
}
