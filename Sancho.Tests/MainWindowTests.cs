using System.Drawing;
using System.Net;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using Sancho.Agents;
using Sancho.Audio;
using Sancho.History;
using Sancho.Providers;
using Sancho.Shell;
using Sancho.Speech;
using Sancho.Storage;
using Sancho.UI;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.Testing;
using Terminal.Gui.Text;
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), NewList(temporary), []);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), NewListWithOneAgent(temporary, provider), [provider]);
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
        using var window = NewWindow(temporary, app, time, NewListWithOneAgent(temporary, provider), [provider]);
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
        // The status line now starts with the Me and Others meters, so the hint needs the width of a typical terminal to show.
        app.Driver!.SetScreenSize(120, 30);
        var time = new FakeTimeProvider();
        using var window = NewWindow(temporary, app, time, NewListWithOneAgent(temporary, provider), [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), NewListWithOneAgent(temporary, provider), [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), NewList(temporary, provider), [provider]);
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
        using var window = NewWindow(temporary, app, time, NewList(temporary, provider), [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), NewListWithOneAgent(temporary, provider), [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), NewListWithOneAgent(temporary, provider), [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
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
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
        var session = app.Begin(window);
        app.LayoutAndDraw(true);

        var rows = AgentRows(window).FrameToScreen();
        Assert.Contains($"Directory not found: {gone}", app.Driver!.ToString()!);
        Assert.True(IsRed(app, new Point(rows.X, rows.Y)), "The unavailable Agent's row isn't red.");
        Assert.False(IsRed(app, new Point(rows.X, rows.Y + 1)), "The available Agent's row is red.");

        app.End(session!);
    }

    [Fact]
    public async Task Run_EnterWhileATurnRuns_QueuesTheMessagesAboveTheInputLineThenSendsThem()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        var width = 120;
        var height = 30;
        app.Driver!.SetScreenSize(width, height);
        var agents = NewList(temporary, new ApplicationMainThread(app), provider);
        agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var queue = window.SubViews.OfType<QueuePanel>().Single();
        var history = window.SubViews.OfType<HistoryPanel>().Single();
        var iterations = 0;
        var step = 0;
        var queueWhileQueued = Rectangle.Empty;
        var historyWhileQueued = Rectangle.Empty;
        IReadOnlyList<string> queuedRows = [];
        IReadOnlyList<Color?> queuedColors = [];
        var queueAfterTurn = Rectangle.Empty;
        var historyAfterTurn = Rectangle.Empty;
        try
        {
            app.Iteration += (_, _) =>
            {
                iterations++;
                switch (step)
                {
                    case 0:
                        inputLine.Text = "one";
                        app.InjectKey(Key.Enter);
                        step = 1;
                        break;
                    case 1 when agents.Selected!.IsWorking:
                        inputLine.Text = "two";
                        app.InjectKey(Key.Enter);
                        step = 2;
                        break;
                    case 2 when agents.Selected!.Queue.Count == 1:
                        inputLine.Text = "three";
                        app.InjectKey(Key.Enter);
                        step = 3;
                        break;
                    case 3 when agents.Selected!.Queue.Count == 2 && queue.FrameToScreen().Height == 2 && history.FrameToScreen().Height == height - 4:
                        queueWhileQueued = queue.FrameToScreen();
                        historyWhileQueued = history.FrameToScreen();
                        queuedRows = [AreaRow(app, queueWhileQueued, 0), AreaRow(app, queueWhileQueued, 1)];
                        queuedColors = [FirstCellForeground(app, queueWhileQueued, 0), FirstCellForeground(app, queueWhileQueued, 1)];
                        provider.Conversations.Single().End();
                        step = 4;
                        break;
                    case 4 when agents.Selected!.Queue.Count == 0 && queue.FrameToScreen().Height == 0 && history.FrameToScreen().Height == height - 2:
                        queueAfterTurn = queue.FrameToScreen();
                        historyAfterTurn = history.FrameToScreen();
                        step = 5;
                        StopEverything(app);
                        break;
                }

                if (iterations == ProcessSafetyStop)
                {
                    StopEverything(app);
                }
            };

            app.Run(window);

            Assert.True(step == 5, "The Queue didn't show above the input line, or the next Turn didn't start.");
            var leftWidth = width * 33 / 100;
            Assert.Equal(new Rectangle(leftWidth, height - 3, width - leftWidth, 2), queueWhileQueued);
            Assert.Equal(new Rectangle(leftWidth, 0, width - leftWidth, height - 4), historyWhileQueued);
            Assert.Equal(new[] { "Me (typed): two", "Me (typed): three" }, queuedRows);
            Assert.Equal(new Color?[] { new Color(ColorName16.Cyan), new Color(ColorName16.Cyan) }, queuedColors);
            Assert.Equal(0, queueAfterTurn.Height);
            Assert.Equal(new Rectangle(leftWidth, 0, width - leftWidth, height - 2), historyAfterTurn);

            var conversation = provider.Conversations.Single();
            Assert.EndsWith("Me (typed): one", await conversation.NextTextAsync());
            Assert.Equal("Me (typed): two\nMe (typed): three", await conversation.NextTextAsync());
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void Run_SevenQueuedMessages_ShowsPlusThreeMore()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewList(temporary, new ApplicationMainThread(app), provider);
        agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var queue = window.SubViews.OfType<QueuePanel>().Single();
        var typed = new Queue<string>(["2", "3", "4", "5", "6", "7", "8"]);
        var iterations = 0;
        var step = 0;
        var queueArea = Rectangle.Empty;
        IReadOnlyList<string> rows = [];
        try
        {
            app.Iteration += (_, _) =>
            {
                iterations++;
                switch (step)
                {
                    case 0:
                        inputLine.Text = "one";
                        app.InjectKey(Key.Enter);
                        step = 1;
                        break;
                    case 1 when agents.Selected!.IsWorking && typed.Count > 0:
                        inputLine.Text = typed.Dequeue();
                        app.InjectKey(Key.Enter);
                        break;
                    case 1 when typed.Count == 0 && queue.FrameToScreen().Height == QueuePanel.MaxLines:
                        queueArea = queue.FrameToScreen();
                        rows = [.. Enumerable.Range(0, queueArea.Height).Select(row => AreaRow(app, queueArea, row))];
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

            Assert.True(step == 2, "The Queue didn't show its five lines.");
            Assert.Equal(QueuePanel.MaxLines, queueArea.Height);
            Assert.Equal(new[] { "+3 more", "Me (typed): 5", "Me (typed): 6", "Me (typed): 7", "Me (typed): 8" }, rows);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public async Task Run_CtrlL_ClearsTheQueue()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewList(temporary, new ApplicationMainThread(app), provider);
        agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var queue = window.SubViews.OfType<QueuePanel>().Single();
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
                        inputLine.Text = "one";
                        app.InjectKey(Key.Enter);
                        step = 1;
                        break;
                    case 1 when agents.Selected!.IsWorking:
                        inputLine.Text = "two";
                        app.InjectKey(Key.Enter);
                        step = 2;
                        break;
                    case 2 when agents.Selected!.Queue.Count == 1:
                        app.InjectKey(Key.L.WithCtrl);
                        step = 3;
                        break;
                    case 3 when agents.Selected!.Queue.Count == 0 && queue.FrameToScreen().Height == 0:
                        provider.Conversations.Single().End();
                        step = 4;
                        break;
                    case 4 when !agents.Selected!.IsWorking:
                        step = 5;
                        StopEverything(app);
                        break;
                }

                if (iterations == ProcessSafetyStop)
                {
                    StopEverything(app);
                }
            };

            app.Run(window);

            Assert.True(step == 5, "Ctrl+L didn't clear the Queue, or a Turn started after the Queue was cleared.");
            var conversation = provider.Conversations.Single();
            Assert.Contains("Me (typed): one", await conversation.NextTextAsync());
            Assert.False(conversation.HasUnreadText);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void Run_SpeechModelLoadFails_StatusLineShowsSpeechModelFailed()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewListWithOneAgent(temporary, provider);
        var time = new FakeTimeProvider();
        using var window = NewWindowFromSavedConfig(temporary, app, time, agents, [provider], out _, out _, out var transcriber);
        using var http = new HttpClient(new NotFoundHandler());
        var models = new SpeechModels(HomeIn(temporary), http, NullLogger<SpeechModels>.Instance);
        var iterations = 0;
        var step = 0;
        _ = Task.Run(
            () => transcriber.LoadAsync(
                models,
                "small.en",
                _ => throw new InvalidOperationException("The recognizer shouldn't be created when the download fails."),
                TestContext.Current.CancellationToken),
            TestContext.Current.CancellationToken);
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (step)
            {
                case 0 when ScreenShows(app, "speech model failed"):
                    step = 1;
                    StopEverything(app);
                    break;
            }

            if (iterations == ProcessSafetyStop)
            {
                StopEverything(app);
            }
        };

        app.Run(window);

        Assert.Equal(1, step);
        Assert.True(iterations < ProcessSafetyStop, "The failed speech model didn't show in the status line in time.");
    }

    [Fact]
    public void Run_TurnRunning_StatusLineShowsTheWorkingTime()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var time = new FakeTimeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewList(temporary, new ApplicationMainThread(app), time, provider);
        agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var iterations = 0;
        var step = 0;
        var atStart = false;
        var afterAdvance = false;
        var afterEnd = false;
        try
        {
            app.Iteration += (_, _) =>
            {
                iterations++;
                switch (step)
                {
                    case 0:
                        inputLine.Text = "one";
                        app.InjectKey(Key.Enter);
                        step = 1;
                        break;
                    case 1 when ScreenShows(app, "working 0:00"):
                        atStart = true;
                        time.Advance(TimeSpan.FromSeconds(75));
                        step = 2;
                        break;
                    case 2 when ScreenShows(app, "working 1:15"):
                        afterAdvance = true;
                        provider.Conversations.Single().End();
                        step = 3;
                        break;
                    case 3 when !agents.Selected!.IsWorking && !ScreenShows(app, "working"):
                        afterEnd = true;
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

            Assert.True(atStart, "The status line didn't show working 0:00 when the Turn started.");
            Assert.True(afterAdvance, "The status line didn't show working 1:15 after 75 seconds.");
            Assert.True(afterEnd, "The status line still shows working after the Turn ended.");
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void Run_WorkingAndUnseenOutput_ShowMarkersInTheAgentList()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewList(temporary, new ApplicationMainThread(app), provider);
        var alpha = agents.Create(provider, temporary.CreateSubdirectory("Alpha"), provider.PermissionOptions[0]);
        var beta = agents.Create(provider, temporary.CreateSubdirectory("Beta"), provider.PermissionOptions[0]);
        agents.Select(alpha);
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var iterations = 0;
        var step = 0;
        var workingRow = string.Empty;
        var markedRow = string.Empty;
        var unmarkedRow = string.Empty;
        var gearAndBulletLineUp = false;
        try
        {
            app.Iteration += (_, _) =>
            {
                iterations++;
                switch (step)
                {
                    case 0:
                        inputLine.Text = "one";
                        app.InjectKey(Key.Enter);
                        step = 1;
                        break;
                    case 1 when ScreenShows(app, "Alpha (Fake Provider) ⚙"):
                        workingRow = AgentRow(app, window, 0);
                        app.InjectKey(Key.CursorDown.WithCtrl);
                        step = 2;
                        break;
                    case 2 when agents.Selected == beta:
                        provider.Conversations.Single().Send(new AgentAnswered(DateTimeOffset.UtcNow, "Done."));
                        step = 3;
                        break;
                    case 3 when ScreenShows(app, "Alpha (Fake Provider) ⚙ •"):
                        markedRow = AgentRow(app, window, 0);
                        gearAndBulletLineUp = GearAndBulletLineUp(app, AgentRows(window).FrameToScreen().Y);
                        app.InjectKey(Key.CursorUp.WithCtrl);
                        step = 4;
                        break;
                    case 4 when agents.Selected == alpha && AgentRow(app, window, 0) == "Alpha (Fake Provider) ⚙":
                        unmarkedRow = AgentRow(app, window, 0);
                        provider.Conversations.Single().End();
                        step = 5;
                        break;
                    case 5 when !alpha.IsWorking:
                        step = 6;
                        StopEverything(app);
                        break;
                }

                if (iterations == ProcessSafetyStop)
                {
                    StopEverything(app);
                }
            };

            app.Run(window);

            Assert.True(step == 6, "The Agent list's markers didn't change as expected.");
            Assert.Equal("Alpha (Fake Provider) ⚙", workingRow);
            Assert.Equal("Alpha (Fake Provider) ⚙ •", markedRow);
            Assert.Equal("Alpha (Fake Provider) ⚙", unmarkedRow);
            Assert.True(gearAndBulletLineUp, "The ⚙ and the • don't take one column each.");
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void Run_EscOnAnEmptyLineDuringATurn_StopsIt()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewList(temporary, new ApplicationMainThread(app), provider);
        agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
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
                        inputLine.Text = "one";
                        app.InjectKey(Key.Enter);
                        step = 1;
                        break;
                    case 1 when ScreenShows(app, "Me (typed): one"):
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

            Assert.True(step == 3, "Esc didn't stop the Turn, or it quit the app.");
            Assert.False(agents.Selected!.IsWorking);
            Assert.True(iterations < ProcessSafetyStop, "Esc didn't stop the Turn in time.");
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void Run_CtrlCWithTwoAgentsWorking_StopsOnlyTheSelectedAgentsTurn()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewList(temporary, new ApplicationMainThread(app), provider);
        var alpha = agents.Create(provider, temporary.CreateSubdirectory("Alpha"), provider.PermissionOptions[0]);
        var beta = agents.Create(provider, temporary.CreateSubdirectory("Beta"), provider.PermissionOptions[0]);
        agents.Select(alpha);
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var iterations = 0;
        var step = 0;
        var alphaWorkingAfterCtrlC = false;
        try
        {
            app.Iteration += (_, _) =>
            {
                iterations++;
                switch (step)
                {
                    case 0:
                        inputLine.Text = "one";
                        app.InjectKey(Key.Enter);
                        step = 1;
                        break;
                    case 1 when alpha.IsWorking:
                        app.InjectKey(Key.CursorDown.WithCtrl);
                        step = 2;
                        break;
                    case 2 when agents.Selected == beta:
                        inputLine.Text = "two";
                        app.InjectKey(Key.Enter);
                        step = 3;
                        break;
                    case 3 when alpha.IsWorking && beta.IsWorking:
                        app.InjectKey(Key.C.WithCtrl);
                        step = 4;
                        break;
                    case 4 when !beta.IsWorking && ScreenShows(app, "(interrupted)"):
                        alphaWorkingAfterCtrlC = alpha.IsWorking;
                        step = 5;
                        StopEverything(app);
                        break;
                }

                if (iterations == ProcessSafetyStop)
                {
                    StopEverything(app);
                }
            };

            app.Run(window);

            Assert.True(step == 5, "Ctrl+C didn't stop the selected Agent's Turn, or it quit the app.");
            Assert.True(alphaWorkingAfterCtrlC, "Ctrl+C stopped the other Agent's Turn too.");
            Assert.Contains(new HistoryLine("(interrupted)", HistoryLineStyle.Dim), beta.HistoryLines());
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void Run_CtrlQWhileAnAgentWorks_AsksAndNKeepsItRunning()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewList(temporary, new ApplicationMainThread(app), provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
        var inputLine = window.SubViews.OfType<TextField>().Single();
        var iterations = 0;
        var step = 0;
        string? question = null;
        var workingAfterAnswer = false;
        try
        {
            app.Iteration += (_, _) =>
            {
                iterations++;
                switch (step)
                {
                    case 0:
                        inputLine.Text = "one";
                        app.InjectKey(Key.Enter);
                        step = 1;
                        break;
                    // InjectKey can run the key, and the dialog's own loop, before it returns, so each step is set before its key.
                    case 1 when agent.IsWorking:
                        step = 2;
                        app.InjectKey(Key.Q.WithCtrl);
                        break;
                    case 2 when app.TopRunnableView is QuestionDialog:
                        question = app.TopRunnableView!.SubViews.OfType<Label>().SingleOrDefault()?.Text;
                        step = 3;
                        app.InjectKey(Key.N);
                        break;
                    case 3 when ReferenceEquals(app.TopRunnableView, window):
                        workingAfterAnswer = agent.IsWorking;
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

            Assert.Equal("1 agent is working. Quit? (y/n)", question);
            Assert.True(step == 4, "The app didn't keep running after n.");
            Assert.True(workingAfterAnswer, "The Turn stopped after n.");
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void Run_CtrlQThenYWhileAnAgentWorks_QuitsAndRecordsTheTurnAsInterrupted()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewList(temporary, new ApplicationMainThread(app), provider);
        var agent = agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider]);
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
                        inputLine.Text = "one";
                        app.InjectKey(Key.Enter);
                        step = 1;
                        break;
                    case 1 when agent.IsWorking:
                        step = 2;
                        app.InjectKey(Key.Q.WithCtrl);
                        break;
                    case 2 when app.TopRunnableView is QuestionDialog:
                        step = 3;
                        app.InjectKey(Key.Y);
                        break;
                }

                if (iterations == ProcessSafetyStop)
                {
                    StopEverything(app);
                }
            };

            app.Run(window);
            agents.CloseAll();

            Assert.True(step == 3, "Ctrl+Q and y didn't quit.");
            Assert.True(iterations < ProcessSafetyStop, "Ctrl+Q and y didn't quit in time.");
            Assert.Equal(TurnOutcome.Interrupted, Assert.IsType<TurnEnded>(agent.History[^1]).Outcome);
        }
        finally
        {
            agents.CloseAll();
        }
    }

    [Fact]
    public void Run_F2MutesMeOnTheSelectedAgentAndSavesIt()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewListWithOneAgent(temporary, provider);
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider], out _, out _);
        var iterations = 0;
        var step = 0;
        var mutedRow = string.Empty;
        var savedWhileMuted = false;
        var unmutedRow = string.Empty;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (step)
            {
                case 0 when ScreenShows(app, "Me on "):
                    app.InjectKey(Key.F2);
                    step = 1;
                    break;
                case 1 when ScreenShows(app, "Me Muted"):
                    mutedRow = AgentRow(app, window, 0);
                    savedWhileMuted = File.ReadAllText(HomeIn(temporary).AgentsFile).Contains("\"meMuted\": true", StringComparison.Ordinal);
                    app.InjectKey(Key.F2);
                    step = 2;
                    break;
                case 2 when ScreenShows(app, "Me on "):
                    unmutedRow = AgentRow(app, window, 0);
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

        Assert.True(step == 3, "F2 didn't mute and unmute Me.");
        Assert.Equal("Sancho (Fake Provider) ⊘", mutedRow);
        Assert.True(savedWhileMuted, "The muted Me wasn't saved to agents.json.");
        Assert.Equal("Sancho (Fake Provider)", unmutedRow);
        Assert.Equal(1, "⊘".GetColumns());
        Assert.True(iterations < ProcessSafetyStop, "F2 didn't mute Me in time.");
    }

    [Fact]
    public void Run_F3TurnsMeetingModeOnAndOffAndCapturesOthersFromThePlaybackDevice()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewListWithOneAgent(temporary, provider);
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider], out _, out var playback);
        var iterations = 0;
        var step = 0;
        var meetingRow = string.Empty;
        string? runningInMeeting = null;
        string? runningAfterToggle = FakeAudioCapture.PlaybackId;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (step)
            {
                case 0 when ScreenShows(app, "Others Muted"):
                    app.InjectKey(Key.F3);
                    step = 1;
                    break;
                case 1 when ScreenShows(app, "Others on "):
                    meetingRow = AgentRow(app, window, 0);
                    runningInMeeting = playback.RunningDeviceId;
                    app.InjectKey(Key.F3);
                    step = 2;
                    break;
                case 2 when ScreenShows(app, "Others Muted"):
                    runningAfterToggle = playback.RunningDeviceId;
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

        Assert.True(step == 3, "F3 didn't turn Meeting mode on and off.");
        Assert.Equal("Sancho (Fake Provider) ♫", meetingRow);
        Assert.Equal(1, "♫".GetColumns());
        Assert.Equal(FakeAudioCapture.PlaybackId, runningInMeeting);
        Assert.Null(runningAfterToggle);
        Assert.True(iterations < ProcessSafetyStop, "F3 didn't toggle Others in time.");
    }

    [Fact]
    public void Run_MicrophoneAtFullLevel_ShowsAFullMeterForMe()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var time = new FakeTimeProvider();
        var agents = NewListWithOneAgent(temporary, provider);
        using var window = NewWindow(temporary, app, time, agents, [provider], out var microphone, out _);
        var iterations = 0;
        var step = 0;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (step)
            {
                case 0 when ScreenShows(app, "Me on ░░░░░░░░"):
                    microphone.Emit(new AudioFrame(time.GetTimestamp(), new float[AudioFrame.Length], 1f));
                    step = 1;
                    break;
                case 1 when ScreenShows(app, "Me on ████████"):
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

        Assert.True(step == 2, "The meter didn't show a full level for Me.");
        Assert.True(iterations < ProcessSafetyStop, "The meter didn't update in time.");
    }

    [Fact]
    public void Run_MicrophoneUnplugged_ShowsItLostUntilItIsPluggedInAgain()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var time = new FakeTimeProvider();
        var agents = NewListWithOneAgent(temporary, provider);
        using var window = NewWindow(temporary, app, time, agents, [provider], out var microphone, out _);
        var iterations = 0;
        var step = 0;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (step)
            {
                case 0 when ScreenShows(app, "Me on "):
                    microphone.Unplug(FakeAudioCapture.MicrophoneId);
                    step = 1;
                    break;
                case 1 when ScreenShows(app, "microphone lost"):
                    microphone.PlugIn(new AudioDevice(FakeAudioCapture.MicrophoneId, "Microphone"));
                    step = 2;
                    break;
                case 2 when ScreenShows(app, "Me on ░░░░░░░░") && !ScreenShows(app, "microphone lost"):
                    microphone.Emit(new AudioFrame(time.GetTimestamp(), new float[AudioFrame.Length], 1f));
                    step = 3;
                    break;
                case 3 when ScreenShows(app, "Me on ████████"):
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

        Assert.True(step == 4, "The lost microphone didn't show, or the meter didn't come back when it was plugged in.");
        Assert.True(iterations < ProcessSafetyStop, "The microphone's state didn't change in time.");
    }

    [Fact]
    public void Run_SavedMicrophoneNotListed_OpensThePickerAtStartup()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        new AppConfig("mic-gone", FakeAudioCapture.PlaybackId, null).Save(HomeIn(temporary));
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        var agents = NewListWithOneAgent(temporary, provider);
        using var window = NewWindowFromSavedConfig(temporary, app, new FakeTimeProvider(), agents, [provider], out _, out _);
        var iterations = 0;
        var step = 0;
        View? topAtStart = null;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (step)
            {
                case 0 when app.TopRunnableView is DevicePickerDialog:
                    topAtStart = app.TopRunnableView;
                    step = 1;
                    StopEverything(app);
                    break;
            }

            if (iterations == ProcessSafetyStop)
            {
                StopEverything(app);
            }
        };

        app.Run(window);

        Assert.IsType<DevicePickerDialog>(topAtStart);
        Assert.True(iterations < ProcessSafetyStop, "The picker didn't open at startup.");
    }

    [Fact]
    public void Run_OldFormatConfigJson_OpensThePickerAtStartup()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        var home = HomeIn(temporary);
        Directory.CreateDirectory(home.Root);
        File.WriteAllText(home.ConfigFile, """{"agent":"claude","model":null,"microphonePriority":["windows:x"]}""");
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        var agents = NewListWithOneAgent(temporary, provider);
        using var window = NewWindowFromSavedConfig(temporary, app, new FakeTimeProvider(), agents, [provider], out _, out _);
        var iterations = 0;
        var step = 0;
        View? topAtStart = null;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (step)
            {
                case 0 when app.TopRunnableView is DevicePickerDialog:
                    topAtStart = app.TopRunnableView;
                    step = 1;
                    StopEverything(app);
                    break;
            }

            if (iterations == ProcessSafetyStop)
            {
                StopEverything(app);
            }
        };

        app.Run(window);

        Assert.IsType<DevicePickerDialog>(topAtStart);
        Assert.True(iterations < ProcessSafetyStop, "The old-format config.json didn't open the picker.");
    }

    [Fact]
    public void Run_NoAgentsAndNoSavedDevices_OpensTheCreationStepsAfterEscClosesThePicker()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        var agents = NewList(temporary, provider);
        using var window = NewWindowFromSavedConfig(temporary, app, new FakeTimeProvider(), agents, [provider], out _, out _);
        var iterations = 0;
        var step = 0;
        View? topAfterEsc = null;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (step)
            {
                case 0 when app.TopRunnableView is DevicePickerDialog:
                    step = 1;
                    app.InjectKey(Key.Esc);
                    break;
                case 1 when app.TopRunnableView is NewAgentDialog:
                    topAfterEsc = app.TopRunnableView;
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

        Assert.IsType<NewAgentDialog>(topAfterEsc);
        Assert.True(iterations < ProcessSafetyStop, "The creation steps didn't open after Esc closed the picker.");
    }

    [Fact]
    public void Run_CtrlCTwiceInThePickerAtStartup_QuitsBeforeAnyCaptureStarts()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        new AppConfig("mic-gone", FakeAudioCapture.PlaybackId, null).Save(HomeIn(temporary));
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        var agents = NewListWithOneAgent(temporary, provider);
        using var window = NewWindowFromSavedConfig(temporary, app, new FakeTimeProvider(), agents, [provider], out var microphone, out _);
        var iterations = 0;
        var step = 0;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (step)
            {
                case 0 when app.TopRunnableView is DevicePickerDialog:
                    step = 1;
                    app.InjectKey(Key.C.WithCtrl);
                    break;
                case 1 when app.TopRunnableView is DevicePickerDialog:
                    step = 2;
                    app.InjectKey(Key.C.WithCtrl);
                    break;
            }

            if (iterations == ProcessSafetyStop)
            {
                StopEverything(app);
            }
        };

        app.Run(window);

        Assert.Equal(2, step);
        Assert.Equal(0, microphone.StartCount);
        Assert.True(iterations < ProcessSafetyStop, "Two Ctrl+C presses in the picker didn't quit.");
    }

    [Fact]
    public void Run_F4OpensTheDevicePicker()
    {
        using var temporary = new TemporaryDirectory();
        var provider = new FakeProvider();
        using var app = Application.Create(new VirtualTimeProvider());
        app.Init();
        app.Driver!.SetScreenSize(120, 30);
        var agents = NewListWithOneAgent(temporary, provider);
        using var window = NewWindow(temporary, app, new FakeTimeProvider(), agents, [provider], out _, out _);
        var iterations = 0;
        var step = 0;
        app.Iteration += (_, _) =>
        {
            iterations++;
            switch (step)
            {
                case 0 when ScreenShows(app, "Me on "):
                    // InjectKey runs the picker's own loop before it returns, so the next step is set before the key.
                    step = 1;
                    app.InjectKey(Key.F4);
                    break;
                case 1 when app.TopRunnableView is DevicePickerDialog:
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

        Assert.True(step == 2, "F4 didn't open the picker.");
        Assert.True(iterations < ProcessSafetyStop, "F4 didn't open the picker in time.");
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

    private static AgentList NewList(TemporaryDirectory temporary, IMainThread mainThread, params IProvider[] providers) =>
        NewList(temporary, mainThread, TimeProvider.System, providers);

    private static AgentList NewList(TemporaryDirectory temporary, IMainThread mainThread, TimeProvider time, params IProvider[] providers)
    {
        var home = HomeIn(temporary);
        return new AgentList(
            new AgentStore(home), home, providers, new ShellCommandRunner(NullLogger<ShellCommandRunner>.Instance),
            mainThread, time, NullLogger<AgentList>.Instance);
    }

    private static AgentList NewListWithOneAgent(TemporaryDirectory temporary, IProvider provider)
    {
        var agents = NewList(temporary, provider);
        agents.Create(provider, temporary.CreateSubdirectory("Sancho"), provider.PermissionOptions[0]);
        return agents;
    }

    private static SanchoHome HomeIn(TemporaryDirectory temporary) => new(Path.Combine(temporary.Path, "home"));

    // A window whose saved devices are both listed, so the picker doesn't open at startup.
    private static MainWindow NewWindow(
        TemporaryDirectory temporary, IApplication app, TimeProvider time, AgentList agents, IEnumerable<IProvider> providers) =>
        NewWindow(temporary, app, time, agents, providers, out _, out _);

    // The same window, which also returns its fake captures for the tests that plug devices in and out or check what runs.
    private static MainWindow NewWindow(
        TemporaryDirectory temporary, IApplication app, TimeProvider time, AgentList agents, IEnumerable<IProvider> providers,
        out FakeAudioCapture microphone, out FakeAudioCapture playback)
    {
        new AppConfig(FakeAudioCapture.MicrophoneId, FakeAudioCapture.PlaybackId, null).Save(HomeIn(temporary));
        return NewWindowFromSavedConfig(temporary, app, time, agents, providers, out microphone, out playback);
    }

    // Loads whatever config.json the home folder holds, so a test can save a different one first.
    private static MainWindow NewWindowFromSavedConfig(
        TemporaryDirectory temporary, IApplication app, TimeProvider time, AgentList agents, IEnumerable<IProvider> providers,
        out FakeAudioCapture microphone, out FakeAudioCapture playback)
    {
        return NewWindowFromSavedConfig(temporary, app, time, agents, providers, out microphone, out playback, out _);
    }

    // The same window, which also returns its Transcriber for the tests that drive its download state.
    private static MainWindow NewWindowFromSavedConfig(
        TemporaryDirectory temporary, IApplication app, TimeProvider time, AgentList agents, IEnumerable<IProvider> providers,
        out FakeAudioCapture microphone, out FakeAudioCapture playback, out Transcriber transcriber)
    {
        microphone = new FakeAudioCapture(Input.Me, new AudioDevice(FakeAudioCapture.MicrophoneId, "Microphone"));
        playback = new FakeAudioCapture(Input.Others, new AudioDevice(FakeAudioCapture.PlaybackId, "Speakers"));
        var audio = new AudioInputs(
            [microphone, playback], HomeIn(temporary), agents, new InlineMainThread(), time, NullLogger<AudioInputs>.Instance);
        audio.Load();
        transcriber = new Transcriber(new InlineMainThread(), time, NullLogger<Transcriber>.Instance);
        return new MainWindow(app, time, agents, providers, audio, transcriber);
    }

    // Answers 404 for every request, so a speech model download fails at once.
    private sealed class NotFoundHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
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

    // The text of one row inside an area of the screen, without the spaces after it.
    private static string AreaRow(IApplication app, Rectangle area, int row) =>
        app.Driver!.ToString()!.Split('\n')[area.Y + row].PadRight(area.X + area.Width).Substring(area.X, area.Width).TrimEnd();

    // The foreground of the first cell of a row inside an area of the screen.
    private static Color? FirstCellForeground(IApplication app, Rectangle area, int row) =>
        app.Driver!.Contents![area.Y + row, area.X].Attribute?.Foreground;

    private static string AgentRow(IApplication app, MainWindow window, int row) =>
        AreaRow(app, AgentRows(window).FrameToScreen(), row);

    // Whether the bullet is drawn two columns after the gear on this row, so the text after them lines up.
    private static bool GearAndBulletLineUp(IApplication app, int row)
    {
        var gear = ColumnOf(app, row, "⚙");
        return gear >= 0 && ColumnOf(app, row, "•") == gear + 2;
    }

    // The column where a grapheme is drawn on a row of the screen, or -1 when it isn't there.
    private static int ColumnOf(IApplication app, int row, string grapheme)
    {
        var cells = app.Driver!.Contents!;
        for (var column = 0; column < cells.GetLength(1); column++)
        {
            if (cells[row, column].Grapheme == grapheme)
            {
                return column;
            }
        }

        return -1;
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
