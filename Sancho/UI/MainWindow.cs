using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sancho.UI;

internal sealed class MainWindow : Window
{
    private static readonly TimeSpan QuitHintDuration = TimeSpan.FromSeconds(2);

    private readonly IApplication _app;
    private readonly TimeProvider _timeProvider;
    private readonly View _statusLine;
    private long? _quitHintShownAt;

    public MainWindow(IApplication app, TimeProvider timeProvider)
    {
        _app = app;
        _timeProvider = timeProvider;
        Title = "Sancho";
        BorderStyle = LineStyle.None;

        var agentList = new FrameView { Title = "Agents", CanFocus = false, X = 0, Y = 0, Width = Dim.Percent(33) };
        var help = new HelpPanel { X = 0, Y = Pos.AnchorEnd(), Width = Dim.Percent(33) };
        agentList.Height = Dim.Fill(to: help);
        var queue = new View { X = Pos.Right(agentList), Width = Dim.Fill(), Height = 0, Visible = false };
        var history = new FrameView { Title = "History", CanFocus = false, X = Pos.Right(agentList), Y = 0, Width = Dim.Fill(), Height = Dim.Fill(Dim.Height(queue) + 2) };
        _statusLine = new View { X = Pos.Right(agentList), Y = Pos.Bottom(history), Width = Dim.Fill(), Height = 1 };
        queue.Y = Pos.Bottom(_statusLine);
        var inputLine = new TextField { X = Pos.Right(agentList), Y = Pos.Bottom(queue), Width = Dim.Fill() };

        Add(agentList, help, queue, history, _statusLine, inputLine);

        _app.Keyboard.KeyDown += OnKeyDown;
        _app.Iteration += OnIteration;
    }

    internal void Quit() => _app.RequestStop();

    internal void StopOrQuit()
    {
        if (QuitHintIsShowing())
        {
            QuitAtOnce();
            return;
        }

        _quitHintShownAt = _timeProvider.GetTimestamp();
        _statusLine.Text = "Press Ctrl+C again to quit";
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _app.Keyboard.KeyDown -= OnKeyDown;
            _app.Iteration -= OnIteration;
        }

        base.Dispose(disposing);
    }

    private bool QuitHintIsShowing() =>
        _quitHintShownAt is { } shownAt && _timeProvider.GetElapsedTime(shownAt) < QuitHintDuration;

    private void QuitAtOnce()
    {
        // RequestStop() stops only the top session, and the main window's session can't end while a dialog runs on top of it.
        if (_app.SessionStack is not { } sessions)
        {
            return;
        }

        foreach (var session in sessions)
        {
            if (session.Runnable is { IsRunning: true } runnable)
            {
                _app.RequestStop(runnable);
            }
        }
    }

    private void OnIteration(object? sender, EventArgs<IApplication?> e)
    {
        // The main loop runs about 20 times a second even when idle, so the hint goes away on time.
        if (_quitHintShownAt is not null && !QuitHintIsShowing())
        {
            _quitHintShownAt = null;
            _statusLine.Text = string.Empty;
        }
    }

    private void OnKeyDown(object? sender, Key key)
    {
        // Dialogs on top of the main window handle their own keys, except Ctrl+C, which quits from them too.
        if (key != Key.C.WithCtrl && !ReferenceEquals(_app.TopRunnableView, this))
        {
            return;
        }

        if (!Shortcuts.TryFind(key, out var run))
        {
            return;
        }

        // Handled even when Run is null, so these keys don't reach the input line or Terminal.Gui's default bindings.
        key.Handled = true;
        run?.Invoke(this);
    }
}
