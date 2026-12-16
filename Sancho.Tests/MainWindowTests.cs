using System.Drawing;
using Sancho.UI;
using Terminal.Gui.App;
using Terminal.Gui.Input;
using Terminal.Gui.Testing;
using Terminal.Gui.Time;
using Terminal.Gui.Views;

namespace Sancho.Tests;

public class MainWindowTests
{
    [Fact]
    public void Layout_AtTwoScreenSizes_SplitsTheScreenIntoThirds()
    {
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        using var window = new MainWindow(app);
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
        using var window = new MainWindow(app);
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
}
