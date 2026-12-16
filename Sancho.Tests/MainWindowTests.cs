using System.Drawing;
using Microsoft.Extensions.Time.Testing;
using Sancho.UI;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Testing;
using Terminal.Gui.Time;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sancho.Tests;

public class MainWindowTests
{
    private const string QuitHint = "Press Ctrl+C again to quit";

    [Fact]
    public void Layout_AtTwoScreenSizes_SplitsTheScreenIntoThirds()
    {
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        using var window = new MainWindow(app, new FakeTimeProvider());
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        AssertLayout(window, 120, 30);
        var help = window.SubViews.OfType<HelpPanel>().Single();
        Assert.True(
            help.Viewport.Width >= HelpPanel.Lines.Max(line => line.Length),
            "The help panel is narrower than its longest row.");

        app.Driver.SetScreenSize(200, 50);
        app.LayoutAndDraw(true);

        AssertLayout(window, 200, 50);

        app.End(session!);
    }

    [Fact]
    public void Run_TypingThenEscThenCtrlQ_TypingReachesTheInputLineAndOnlyCtrlQQuits()
    {
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new MainWindow(app, new FakeTimeProvider());
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var iterations = 0;
        var runningAfterEsc = false;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 1:
                    app.InjectKey(Key.H);
                    app.InjectKey(Key.I);
                    app.InjectKey(Key.Esc);
                    break;
                case 10:
                    runningAfterEsc = true;
                    app.InjectKey(Key.Q.WithCtrl);
                    break;
                case 100:
                    // Safety net: if Ctrl+Q doesn't quit, the test fails instead of hanging.
                    app.RequestStop();
                    break;
            }
        };

        app.Run(window);

        Assert.Equal("hi", inputLine.Text);
        Assert.True(runningAfterEsc);
        Assert.True(iterations < 100, "Ctrl+Q didn't quit.");
    }

    [Fact]
    public void Run_CtrlCTwiceWithinTwoSeconds_Quits()
    {
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        var time = new FakeTimeProvider();
        using var window = new MainWindow(app, time);
        var iterations = 0;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 1:
                    app.InjectKey(Key.C.WithCtrl);
                    break;
                case 2:
                    time.Advance(TimeSpan.FromSeconds(1));
                    app.InjectKey(Key.C.WithCtrl);
                    break;
                case 100:
                    // Safety net: if the second press doesn't quit, the test fails instead of hanging.
                    app.RequestStop();
                    break;
            }
        };

        app.Run(window);

        Assert.True(iterations < 100, "Two Ctrl+C presses 1 second apart didn't quit.");
    }

    [Fact]
    public void Run_CtrlCTwiceThreeSecondsApart_ShowsTheHintEachTimeAndKeepsRunning()
    {
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        var time = new FakeTimeProvider();
        using var window = new MainWindow(app, time);
        var iterations = 0;
        var hintAfterFirstPress = false;
        var hintAfterThreeSeconds = true;
        var hintAfterSecondPress = false;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 1:
                    app.InjectKey(Key.C.WithCtrl);
                    break;
                case 3:
                    hintAfterFirstPress = ScreenShows(app, QuitHint);
                    time.Advance(TimeSpan.FromSeconds(3));
                    break;
                case 5:
                    hintAfterThreeSeconds = ScreenShows(app, QuitHint);
                    app.InjectKey(Key.C.WithCtrl);
                    break;
                case 7:
                    hintAfterSecondPress = ScreenShows(app, QuitHint);
                    break;
                case 20:
                    app.RequestStop();
                    break;
            }
        };

        app.Run(window);

        Assert.True(hintAfterFirstPress, "The first press didn't show the hint.");
        Assert.False(hintAfterThreeSeconds, "The hint was still showing after 3 seconds.");
        Assert.True(hintAfterSecondPress, "The second press didn't show the hint again.");
        Assert.True(iterations >= 20, "Ctrl+C quit although the presses were 3 seconds apart.");
    }

    [Fact]
    public void Run_CtrlCTwiceWithADialogOpen_Quits()
    {
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new MainWindow(app, new FakeTimeProvider());
        using var dialog = new Dialog { Title = "Test dialog" };
        var iterations = 0;
        View? topWhenPressed = null;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 1:
                    // Runs the dialog on top of the main window. This call returns when the dialog's session ends.
                    app.Run(dialog);
                    break;
                case 2:
                    topWhenPressed = app.TopRunnableView;
                    app.InjectKey(Key.C.WithCtrl);
                    break;
                case 3:
                    app.InjectKey(Key.C.WithCtrl);
                    break;
                case 100:
                    // Safety net: stop both sessions, so the test fails instead of hanging.
                    app.RequestStop(dialog);
                    app.RequestStop(window);
                    break;
            }
        };

        app.Run(window);

        Assert.Same(dialog, topWhenPressed);
        Assert.True(iterations < 100, "Two Ctrl+C presses with a dialog open didn't quit.");
    }

    private static void AssertLayout(MainWindow window, int width, int height)
    {
        var leftWidth = width * 33 / 100;
        var helpHeight = HelpPanel.Lines.Count + 2;

        var agentList = window.SubViews.OfType<FrameView>().Single(view => view.Title == "Agents");
        var help = window.SubViews.OfType<HelpPanel>().Single();
        var history = window.SubViews.OfType<FrameView>().Single(view => view.Title == "History");
        var inputLine = window.SubViews.OfType<TextField>().Single();

        Assert.Equal(new Rectangle(0, 0, leftWidth, height - helpHeight), agentList.FrameToScreen());
        Assert.Equal(new Rectangle(0, height - helpHeight, leftWidth, helpHeight), help.FrameToScreen());
        Assert.Equal(new Rectangle(leftWidth, 0, width - leftWidth, height - 2), history.FrameToScreen());
        Assert.Equal(new Rectangle(leftWidth, height - 1, width - leftWidth, 1), inputLine.FrameToScreen());
    }

    private static bool ScreenShows(IApplication app, string text) =>
        app.Driver!.ToString()!.Contains(text, StringComparison.Ordinal);
}
