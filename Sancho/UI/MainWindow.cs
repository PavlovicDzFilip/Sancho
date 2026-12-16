using Sancho.Agents;
using Sancho.Providers;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Sancho.UI;

internal sealed class MainWindow : Window
{
    private static readonly TimeSpan QuitHintDuration = TimeSpan.FromSeconds(2);

    private readonly IApplication _app;
    private readonly TimeProvider _timeProvider;
    private readonly AgentList _agents;
    private readonly List<IProvider> _providers;
    private readonly View _statusLine;
    private readonly Label _unavailableReason;
    private long? _quitHintShownAt;

    public MainWindow(IApplication app, TimeProvider timeProvider, AgentList agents, IEnumerable<IProvider> providers)
    {
        _app = app;
        _timeProvider = timeProvider;
        _agents = agents;
        _providers = [.. providers];
        Title = "Sancho";
        BorderStyle = LineStyle.None;

        var agentList = new AgentListView(agents) { X = 0, Y = 0, Width = Dim.Percent(33) };
        var help = new HelpPanel { X = 0, Y = Pos.AnchorEnd(), Width = Dim.Percent(33) };
        agentList.Height = Dim.Fill(to: help);
        var queue = new View { X = Pos.Right(agentList), Width = Dim.Fill(), Height = 0, Visible = false };
        var history = new FrameView { Title = "History", CanFocus = false, X = Pos.Right(agentList), Y = 0, Width = Dim.Fill(), Height = Dim.Fill(Dim.Height(queue) + 2) };
        _unavailableReason = new Label { X = 0, Y = 0, Width = Dim.Fill(), Height = Dim.Fill() };
        _unavailableReason.SetScheme(new Scheme(new Attribute(new Color(ColorName16.Red), Color.None)));
        history.Add(_unavailableReason);
        _statusLine = new View { X = Pos.Right(agentList), Y = Pos.Bottom(history), Width = Dim.Fill(), Height = 1 };
        queue.Y = Pos.Bottom(_statusLine);
        var inputLine = new TextField { X = Pos.Right(agentList), Y = Pos.Bottom(queue), Width = Dim.Fill() };

        Add(agentList, help, queue, history, _statusLine, inputLine);

        ShowUnavailableReason();
        _app.Keyboard.KeyDown += OnKeyDown;
        _app.Iteration += OnIteration;
        _agents.Changed += ShowUnavailableReason;
        IsRunningChanged += OnIsRunningChanged;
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

    internal void CreateAgent()
    {
        var installed = _providers.Where(provider => provider.IsInstalled()).ToList();
        using var dialog = new NewAgentDialog(_app, _agents, installed, Directory.GetCurrentDirectory());
        _app.Run(dialog);
    }

    internal void RenameAgent()
    {
        if (_agents.Selected is { } agent)
        {
            using var dialog = new RenameAgentDialog(_app, _agents, agent);
            _app.Run(dialog);
        }
    }

    internal void DeleteAgent()
    {
        if (_agents.Selected is { } agent && QuestionDialog.Ask(_app, $"Delete agent {agent.Name}? (y/n)"))
        {
            _agents.Delete(agent);
        }
    }

    internal void SelectPreviousAgent() => _agents.SelectPrevious();

    internal void SelectNextAgent() => _agents.SelectNext();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _app.Keyboard.KeyDown -= OnKeyDown;
            _app.Iteration -= OnIteration;
            _agents.Changed -= ShowUnavailableReason;
            IsRunningChanged -= OnIsRunningChanged;
        }

        base.Dispose(disposing);
    }

    private void ShowUnavailableReason() => _unavailableReason.Text = _agents.Selected?.UnavailableReason ?? string.Empty;

    private void OnIsRunningChanged(object? sender, EventArgs<bool> e)
    {
        // IsRunningChanged is raised inside Begin, and IApplication.Invoke runs at once on the main thread, so a dialog started
        // here would run before the main loop, and a double Ctrl+C then couldn't end the main window. A zero timeout waits for the loop.
        if (e.Value)
        {
            _app.AddTimeout(TimeSpan.Zero, OpenStartupDialogs);
        }
    }

    private bool OpenStartupDialogs()
    {
        if (_agents.Agents.Count == 0)
        {
            CreateAgent();
        }

        return false;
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
