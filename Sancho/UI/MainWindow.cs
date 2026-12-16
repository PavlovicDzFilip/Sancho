using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;

namespace Sancho.UI;

internal sealed class MainWindow : Window
{
    private readonly IApplication _app;

    public MainWindow(IApplication app)
    {
        _app = app;
        Title = "Sancho";
        BorderStyle = LineStyle.None;

        var agentList = new FrameView { Title = "Agents", CanFocus = false, X = 0, Y = 0, Width = Dim.Percent(33) };
        var help = new HelpPanel { X = 0, Y = Pos.AnchorEnd(), Width = Dim.Percent(33) };
        agentList.Height = Dim.Fill(to: help);
        var queue = new View { X = Pos.Right(agentList), Width = Dim.Fill(), Height = 0, Visible = false };
        var history = new FrameView { Title = "History", CanFocus = false, X = Pos.Right(agentList), Y = 0, Width = Dim.Fill(), Height = Dim.Fill(Dim.Height(queue) + 2) };
        var statusLine = new View { X = Pos.Right(agentList), Y = Pos.Bottom(history), Width = Dim.Fill(), Height = 1 };
        queue.Y = Pos.Bottom(statusLine);
        var inputLine = new TextField { X = Pos.Right(agentList), Y = Pos.Bottom(queue), Width = Dim.Fill() };

        Add(agentList, help, queue, history, statusLine, inputLine);

        _app.Keyboard.KeyDown += OnKeyDown;
    }

    internal void Quit() => _app.RequestStop();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _app.Keyboard.KeyDown -= OnKeyDown;
        }

        base.Dispose(disposing);
    }

    private void OnKeyDown(object? sender, Key key)
    {
        // Dialogs on top of the main window handle their own keys.
        if (!ReferenceEquals(_app.TopRunnableView, this))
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
