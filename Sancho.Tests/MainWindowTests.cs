using System.Drawing;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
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

public class MainWindowTests
{
    private const string QuitHint = "Press Ctrl+C again to quit";

    // About 30 seconds, since the main loop runs about 20 iterations a second. A test that waits for a process stops there, so it fails instead of hanging.
    private const int ProcessSafetyStop = 600;

    [Fact]
    public void Layout_AtTwoScreenSizes_SplitsTheScreenIntoThirds()
    {
        using var temporary = new TemporaryDirectory();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        using var window = new MainWindow(app, new FakeTimeProvider(), NewList(temporary), []);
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
    public void Run_TypingThenEscThenCtrlQ_EscClearsTheLineAndOnlyCtrlQQuits()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new MainWindow(app, new FakeTimeProvider(), NewListWithOneAgent(temporary, provider), [provider]);
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var iterations = 0;
        string? textBeforeEsc = null;
        string? textAfterEsc = null;
        var runningAfterEsc = false;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 1:
                    app.InjectKey(Key.H);
                    app.InjectKey(Key.I);
                    break;
                case 2:
                    textBeforeEsc = inputLine.Text;
                    app.InjectKey(Key.Esc);
                    break;
                case 10:
                    textAfterEsc = inputLine.Text;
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

        Assert.Equal("hi", textBeforeEsc);
        Assert.Equal(string.Empty, textAfterEsc);
        Assert.True(runningAfterEsc, "Esc quit the app.");
        Assert.True(iterations < 100, "Ctrl+Q didn't quit.");
    }

    [Fact]
    public void Run_CtrlCTwiceWithinTwoSeconds_Quits()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        var time = new FakeTimeProvider();
        using var window = new MainWindow(app, time, NewListWithOneAgent(temporary, provider), [provider]);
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
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        var time = new FakeTimeProvider();
        using var window = new MainWindow(app, time, NewListWithOneAgent(temporary, provider), [provider]);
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
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new MainWindow(app, new FakeTimeProvider(), NewListWithOneAgent(temporary, provider), [provider]);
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

    [Fact]
    public void Run_NoAgentsAndOneProviderInstalled_OpensTheCreationStepsByThemselves()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new MainWindow(app, new FakeTimeProvider(), NewList(temporary, provider), [provider]);
        var iterations = 0;
        View? topAfterStart = null;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 5:
                    topAfterStart = app.TopRunnableView;
                    StopEverything(app);
                    break;
                case 100:
                    // Safety net: stop every session, so the test fails instead of hanging.
                    StopEverything(app);
                    break;
            }
        };

        app.Run(window);

        Assert.IsType<NewAgentDialog>(topAfterStart);
        Assert.True(iterations < 100, "The creation steps didn't open by themselves.");
    }

    [Fact]
    public void Run_CtrlCTwiceOneSecondApartWhileTheCreationStepsAreOpen_Quits()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        var time = new FakeTimeProvider();
        using var window = new MainWindow(app, time, NewList(temporary, provider), [provider]);
        var iterations = 0;
        View? topWhenPressed = null;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 5:
                    topWhenPressed = app.TopRunnableView;
                    app.InjectKey(Key.C.WithCtrl);
                    break;
                case 6:
                    time.Advance(TimeSpan.FromSeconds(1));
                    app.InjectKey(Key.C.WithCtrl);
                    break;
                case 100:
                    // Safety net: stop every session, so the test fails instead of hanging.
                    StopEverything(app);
                    break;
            }
        };

        app.Run(window);

        Assert.IsType<NewAgentDialog>(topWhenPressed);
        Assert.True(iterations < 100, "Two Ctrl+C presses 1 second apart didn't quit with the creation steps open.");
    }

    [Fact]
    public void Run_CtrlUpThenCtrlDownWithTwoAgents_SelectsThePreviousThenTheNextAgent()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var alpha = agents.Create(provider, temporary.CreateSubdirectory("Alpha"), provider.PermissionOptions[0]);
        var beta = agents.Create(provider, temporary.CreateSubdirectory("Beta"), provider.PermissionOptions[0]);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new MainWindow(app, new FakeTimeProvider(), agents, [provider]);
        var iterations = 0;
        Agent? afterCtrlUp = null;
        Agent? afterCtrlDown = null;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 1:
                    app.InjectKey(Key.CursorUp.WithCtrl);
                    break;
                case 3:
                    afterCtrlUp = agents.Selected;
                    app.InjectKey(Key.CursorDown.WithCtrl);
                    break;
                case 5:
                    afterCtrlDown = agents.Selected;
                    StopEverything(app);
                    break;
                case 100:
                    // Safety net: stop every session, so the test fails instead of hanging.
                    StopEverything(app);
                    break;
            }
        };

        app.Run(window);

        Assert.Same(alpha, afterCtrlUp);
        Assert.Same(beta, afterCtrlDown);
        Assert.True(iterations < 100, "Ctrl+Up and Ctrl+Down didn't end the test in time.");
    }

    [Fact]
    public void Run_CtrlDeleteThenY_DeletesTheSelectedAgent()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var alpha = agents.Create(provider, temporary.CreateSubdirectory("Alpha"), provider.PermissionOptions[0]);
        agents.Create(provider, temporary.CreateSubdirectory("Beta"), provider.PermissionOptions[0]);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new MainWindow(app, new FakeTimeProvider(), agents, [provider]);
        var iterations = 0;
        string? question = null;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 1:
                    app.InjectKey(Key.Delete.WithCtrl);
                    break;
                case 2:
                    question = app.TopRunnableView?.SubViews.OfType<Label>().SingleOrDefault()?.Text;
                    app.InjectKey(Key.Y);
                    break;
                case 6:
                    StopEverything(app);
                    break;
                case 100:
                    // Safety net: stop every session, so the test fails instead of hanging.
                    StopEverything(app);
                    break;
            }
        };

        app.Run(window);

        Assert.Equal("Delete agent Beta? (y/n)", question);
        Assert.Equal(new[] { "Alpha" }, agents.Agents.Select(agent => agent.Name));
        Assert.Same(alpha, agents.Selected);
        Assert.True(iterations < 100, "Ctrl+Delete and y didn't end the test in time.");
    }

    [Fact]
    public void Run_CtrlDeleteThenN_KeepsTheSelectedAgent()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        agents.Create(provider, temporary.CreateSubdirectory("Alpha"), provider.PermissionOptions[0]);
        var beta = agents.Create(provider, temporary.CreateSubdirectory("Beta"), provider.PermissionOptions[0]);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new MainWindow(app, new FakeTimeProvider(), agents, [provider]);
        var iterations = 0;
        View? topWhenAsked = null;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 1:
                    app.InjectKey(Key.Delete.WithCtrl);
                    break;
                case 2:
                    topWhenAsked = app.TopRunnableView;
                    app.InjectKey(Key.N);
                    break;
                case 6:
                    StopEverything(app);
                    break;
                case 100:
                    // Safety net: stop every session, so the test fails instead of hanging.
                    StopEverything(app);
                    break;
            }
        };

        app.Run(window);

        Assert.IsType<QuestionDialog>(topWhenAsked);
        Assert.Equal(new[] { "Alpha", "Beta" }, agents.Agents.Select(agent => agent.Name));
        Assert.Same(beta, agents.Selected);
        Assert.True(iterations < 100, "Ctrl+Delete and n didn't end the test in time.");
    }

    [Fact]
    public void Run_CtrlNThenEnterTwice_CreatesAnAgentInTheCurrentDirectory()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewListWithOneAgent(temporary, provider);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new MainWindow(app, new FakeTimeProvider(), agents, [provider]);
        var currentDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(Directory.GetCurrentDirectory()));
        var iterations = 0;
        NewAgentDialog? dialog = null;
        NewAgentStep? stepAtStart = null;
        string? directoryAtStart = null;
        NewAgentStep? stepAfterFirstEnter = null;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 1:
                    app.InjectKey(Key.N.WithCtrl);
                    break;
                case 2:
                    dialog = app.TopRunnableView as NewAgentDialog;
                    stepAtStart = dialog?.Step;
                    directoryAtStart = dialog?.CurrentDirectory;
                    app.InjectKey(Key.Enter);
                    break;
                case 4:
                    stepAfterFirstEnter = dialog?.Step;
                    app.InjectKey(Key.Enter);
                    break;
                case 6:
                    StopEverything(app);
                    break;
                case 100:
                    // Safety net: stop every session, so the test fails instead of hanging.
                    StopEverything(app);
                    break;
            }
        };

        app.Run(window);

        Assert.NotNull(dialog);
        Assert.Equal(NewAgentStep.Directory, stepAtStart);
        Assert.Equal(currentDirectory, directoryAtStart);
        Assert.Equal(NewAgentStep.Permissions, stepAfterFirstEnter);
        Assert.Equal(2, agents.Agents.Count);
        var created = agents.Agents[1];
        Assert.Equal(currentDirectory, created.Directory);
        Assert.Same(provider, created.Provider);
        Assert.Equal(provider.PermissionOptions[0], created.Permission);
        Assert.True(iterations < 100, "Ctrl+N and two Enters didn't end the test in time.");
    }

    [Fact]
    public void Run_CtrlR_RenamesTheSelectedAgent()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewListWithOneAgent(temporary, provider);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new MainWindow(app, new FakeTimeProvider(), agents, [provider]);
        var iterations = 0;
        View? topWhenRenaming = null;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 1:
                    app.InjectKey(Key.R.WithCtrl);
                    break;
                case 2:
                    topWhenRenaming = app.TopRunnableView;
                    app.TopRunnableView!.SubViews.OfType<TextField>().Single().Text = "Renamed";
                    app.InjectKey(Key.Enter);
                    break;
                case 6:
                    StopEverything(app);
                    break;
                case 100:
                    // Safety net: stop every session, so the test fails instead of hanging.
                    StopEverything(app);
                    break;
            }
        };

        app.Run(window);

        Assert.IsType<RenameAgentDialog>(topWhenRenaming);
        Assert.Equal("Renamed", agents.Agents.Single().Name);
        Assert.True(iterations < 100, "Ctrl+R and Enter didn't end the test in time.");
    }

    [Fact]
    public void Run_ClickingTheSecondAgentRow_SelectsThatAgent()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var agents = NewList(temporary, provider);
        var alpha = agents.Create(provider, temporary.CreateSubdirectory("Alpha"), provider.PermissionOptions[0]);
        var beta = agents.Create(provider, temporary.CreateSubdirectory("Beta"), provider.PermissionOptions[0]);
        agents.Select(alpha);
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new MainWindow(app, new FakeTimeProvider(), agents, [provider]);
        var iterations = 0;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 2:
                    var rows = AgentRows(window).FrameToScreen();
                    var secondRow = new Point(rows.X, rows.Y + 1);
                    app.InjectMouse(new Mouse { ScreenPosition = secondRow, Flags = MouseFlags.LeftButtonPressed });
                    app.InjectMouse(new Mouse { ScreenPosition = secondRow, Flags = MouseFlags.LeftButtonReleased });
                    break;
                case 5:
                    StopEverything(app);
                    break;
                case 100:
                    // Safety net: stop every session, so the test fails instead of hanging.
                    StopEverything(app);
                    break;
            }
        };

        app.Run(window);

        Assert.Same(beta, agents.Selected);
        Assert.True(iterations < 100, "The click didn't end the test in time.");
    }

    [Fact]
    public void Run_EnterOnAShellCommand_ShowsItsOutputAndClearsTheLine()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewList(temporary, new ApplicationMainThread(app), provider);
        agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        using var window = new MainWindow(app, new FakeTimeProvider(), agents, [provider]);
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var iterations = 0;
        var step = 0;
        try
        {
            app.Iteration += (_, _) =>
            {
                iterations++;
                switch (step)
                {
                    case 0:
                        inputLine.Text = "!Write-Output hello";
                        app.InjectKey(Key.Enter);
                        step = 1;
                        break;
                    case 1 when ShowsLineBelow(app, "! Write-Output hello", "hello"):
                        step = 2;
                        StopEverything(app);
                        break;
                }

                if (iterations == ProcessSafetyStop)
                {
                    StopEverything(app);
                }
            };

            app.Run(window);

            Assert.True(step == 2, "The output didn't show before the safety stop.");
            Assert.Equal(string.Empty, inputLine.Text);
            Assert.True(iterations < ProcessSafetyStop, "The Shell command didn't show its output in time.");
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void Run_EnterOnASlashLine_ShowsTheNote()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        using var window = new MainWindow(app, new FakeTimeProvider(), NewListWithOneAgent(temporary, provider), [provider]);
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var iterations = 0;
        var step = 0;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (step)
            {
                case 0:
                    inputLine.Text = "/compact";
                    app.InjectKey(Key.Enter);
                    step = 1;
                    break;
                case 1 when ScreenShows(app, "Slash commands aren't supported."):
                    step = 2;
                    StopEverything(app);
                    break;
            }

            if (iterations == 100)
            {
                // Safety net: stop every session, so the test fails instead of hanging.
                StopEverything(app);
            }
        };

        app.Run(window);

        Assert.True(step == 2, "The note didn't show.");
        Assert.True(iterations < 100, "The note didn't show in time.");
    }

    [Fact]
    public void Run_EscOnAnEmptyLine_StopsTheShellCommand()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewList(temporary, new ApplicationMainThread(app), provider);
        agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        using var window = new MainWindow(app, new FakeTimeProvider(), agents, [provider]);
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var iterations = 0;
        var step = 0;
        try
        {
            app.Iteration += (_, _) =>
            {
                iterations++;
                switch (step)
                {
                    case 0:
                        inputLine.Text = "!ping -n 30 127.0.0.1";
                        app.InjectKey(Key.Enter);
                        step = 1;
                        break;
                    case 1 when ScreenShows(app, "Reply from"):
                        app.InjectKey(Key.Esc);
                        step = 2;
                        break;
                    case 2 when ScreenShows(app, "(interrupted)"):
                        step = 3;
                        StopEverything(app);
                        break;
                }

                if (iterations == ProcessSafetyStop)
                {
                    StopEverything(app);
                }
            };

            app.Run(window);

            Assert.True(step == 3, "Esc didn't stop the Shell command, or it quit the app.");
            Assert.True(iterations < ProcessSafetyStop, "Esc didn't stop the Shell command in time.");
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void Run_CtrlC_StopsTheShellCommandAndShowsTheHint()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewList(temporary, new ApplicationMainThread(app), provider);
        agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        using var window = new MainWindow(app, new FakeTimeProvider(), agents, [provider]);
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var iterations = 0;
        var step = 0;
        try
        {
            app.Iteration += (_, _) =>
            {
                iterations++;
                switch (step)
                {
                    case 0:
                        inputLine.Text = "!ping -n 30 127.0.0.1";
                        app.InjectKey(Key.Enter);
                        step = 1;
                        break;
                    case 1 when ScreenShows(app, "Reply from"):
                        app.InjectKey(Key.C.WithCtrl);
                        step = 2;
                        break;
                    case 2 when ScreenShows(app, "(interrupted)") && ScreenShows(app, QuitHint):
                        step = 3;
                        break;
                    case 3:
                        // Still running after the first press: the Shell command stopped and the app carried on.
                        step = 4;
                        StopEverything(app);
                        break;
                }

                if (iterations == ProcessSafetyStop)
                {
                    StopEverything(app);
                }
            };

            app.Run(window);

            Assert.True(step == 4, "Ctrl+C didn't stop the Shell command and show the hint, or it quit the app.");
            Assert.True(iterations < ProcessSafetyStop, "Ctrl+C didn't stop the Shell command in time.");
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void Run_PastingTwoLines_PutsThemOnTheInputLineWithASpace()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        using var window = new MainWindow(app, new FakeTimeProvider(), NewListWithOneAgent(temporary, provider), [provider]);
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var iterations = 0;
        string? pasted = null;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 1:
                    app.RaisePasteEvent("one\r\ntwo");
                    break;
                case 2:
                    pasted = inputLine.Text;
                    StopEverything(app);
                    break;
                case 100:
                    // Safety net: stop every session, so the test fails instead of hanging.
                    StopEverything(app);
                    break;
            }
        };

        app.Run(window);

        Assert.Equal("one two", pasted);
        Assert.True(iterations < 100, "The paste didn't end the test in time.");
    }

    [Fact]
    public void Run_PgUpThenCtrlEnd_ScrollsHistoryAndJumpsBack()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var saved = NewListWithOneAgent(temporary, provider);
        WriteShellCommands(temporary, saved.Agents.Single(), 30);
        var agents = NewList(temporary, provider);
        agents.Load();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        using var window = new MainWindow(app, new FakeTimeProvider(), agents, [provider]);
        var iterations = 0;
        var newestShownAtStart = false;
        var newestHiddenAfterPageUp = false;
        var newestShownAfterCtrlEnd = false;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (iterations)
            {
                case 2:
                    newestShownAtStart = ScreenShows(app, "! command 30");
                    app.InjectKey(Key.PageUp);
                    break;
                case 4:
                    newestHiddenAfterPageUp = !ScreenShows(app, "! command 30");
                    app.InjectKey(Key.End.WithCtrl);
                    break;
                case 6:
                    newestShownAfterCtrlEnd = ScreenShows(app, "! command 30");
                    StopEverything(app);
                    break;
                case 100:
                    // Safety net: stop every session, so the test fails instead of hanging.
                    StopEverything(app);
                    break;
            }
        };

        app.Run(window);

        Assert.True(newestShownAtStart, "The newest line isn't shown before scrolling.");
        Assert.True(newestHiddenAfterPageUp, "PgUp didn't hide the newest line.");
        Assert.True(newestShownAfterCtrlEnd, "Ctrl+End didn't show the newest line again.");
        Assert.True(iterations < 100, "PgUp and Ctrl+End didn't end the test in time.");
    }

    [Fact]
    public void Draw_AgentWhoseDirectoryWasDeletedBeforeLoad_ShowsTheReasonAndARedRow()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var gone = temporary.CreateSubdirectory("Gone");
        var available = temporary.CreateSubdirectory("Available");
        var saved = NewList(temporary, provider);
        saved.Create(provider, gone, provider.PermissionOptions[0]);
        saved.Create(provider, available, provider.PermissionOptions[0]);
        Directory.Delete(gone);
        var agents = NewList(temporary, provider);
        agents.Load();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(200, 50);
        using var window = new MainWindow(app, new FakeTimeProvider(), agents, [provider]);
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        var rows = AgentRows(window).FrameToScreen();
        Assert.Contains($"Directory not found: {gone}", app.Driver!.ToString()!);
        Assert.True(IsRed(app, new Point(rows.X, rows.Y)), "The unavailable Agent's row isn't red.");
        Assert.False(IsRed(app, new Point(rows.X, rows.Y + 1)), "The available Agent's row is red.");

        app.End(session!);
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

    private static AgentList NewList(TemporaryDirectory temporary, params IProvider[] providers) =>
        NewList(temporary, new InlineMainThread(), providers);

    private static AgentList NewList(TemporaryDirectory temporary, IMainThread mainThread, params IProvider[] providers)
    {
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        return new AgentList(
            new AgentStore(home), home, providers, new ShellCommandRunner(NullLogger<ShellCommandRunner>.Instance),
            mainThread, TimeProvider.System, NullLogger<AgentList>.Instance);
    }

    private static AgentList NewListWithOneAgent(TemporaryDirectory temporary, IProvider provider)
    {
        var agents = NewList(temporary, provider);
        agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        return agents;
    }

    private static void StopEverything(IApplication app)
    {
        // Every running session is stopped, dialogs included, as MainWindow.QuitAtOnce does.
        if (app.SessionStack is not { } sessions)
        {
            return;
        }

        foreach (var session in sessions)
        {
            if (session.Runnable is { IsRunning: true } runnable)
            {
                app.RequestStop(runnable);
            }
        }
    }

    private static ListView AgentRows(MainWindow window) =>
        window.SubViews.OfType<AgentListView>().Single().SubViews.OfType<ListView>().Single();

    private static bool IsRed(IApplication app, Point position) =>
        app.Driver!.Contents![position.Y, position.X].Attribute is { Foreground: var foreground }
        && foreground.Equals(new Color(ColorName16.Red));

    private static bool ScreenShows(IApplication app, string text) =>
        app.Driver!.ToString()!.Contains(text, StringComparison.Ordinal);

    private static bool ShowsLineBelow(IApplication app, string text, string below)
    {
        var lines = app.Driver!.ToString()!.Split('\n');
        var row = Array.FindIndex(lines, line => line.Contains(text, StringComparison.Ordinal));
        return row >= 0 && row + 1 < lines.Length && lines[row + 1].Contains(below, StringComparison.Ordinal);
    }

    private static void WriteShellCommands(TemporaryDirectory temporary, Agent agent, int count)
    {
        var home = new SanchoHome(Path.Combine(temporary.Path, "home"));
        var history = new HistoryFile(home.HistoryPath(agent.Id));
        for (var number = 1; number <= count; number++)
        {
            history.Append(new ShellCommandRan(DateTimeOffset.UtcNow, $"command {number:D2}", "", 0, 0));
        }
    }
}
