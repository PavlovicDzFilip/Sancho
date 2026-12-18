using Sancho.Agents;
using Sancho.Audio;
using Sancho.History;
using Sancho.Providers;
using Sancho.Speech;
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
    private readonly AgentList _agents;
    private readonly AudioInputs _audio;
    private readonly Transcriber _transcriber;
    private readonly List<IProvider> _providers;
    private readonly HistoryPanel _history;
    private readonly StatusLine _statusLine;
    private readonly TextField _inputLine;
    private long? _quitHintShownAt;
    private bool _quitting;

    public MainWindow(
        IApplication app, TimeProvider timeProvider, AgentList agents, IEnumerable<IProvider> providers, AudioInputs audio,
        Transcriber transcriber)
    {
        _app = app;
        _timeProvider = timeProvider;
        _agents = agents;
        _audio = audio;
        _transcriber = transcriber;
        _providers = [.. providers];
        Title = "Sancho";
        BorderStyle = LineStyle.None;

        var agentList = new AgentListView(agents) { X = 0, Y = 0, Width = Dim.Percent(33) };
        var help = new HelpPanel { X = 0, Y = Pos.AnchorEnd(), Width = Dim.Percent(33) };
        agentList.Height = Dim.Fill(to: help);
        var queue = new QueuePanel(agents) { X = Pos.Right(agentList), Width = Dim.Fill() };
        // From the Queue's own count rather than Dim.Height(queue): the Queue is laid out after History, so its height would be stale here.
        _history = new HistoryPanel(agents) { X = Pos.Right(agentList), Y = 0, Width = Dim.Fill(), Height = Dim.Fill(Dim.Func(_ => queue.LineCount + 2)) };
        _statusLine = new StatusLine { X = Pos.Right(agentList), Y = Pos.Bottom(_history), Width = Dim.Fill(), Height = 1 };
        queue.Y = Pos.Bottom(_statusLine);
        _inputLine = new TextField { X = Pos.Right(agentList), Y = Pos.Bottom(queue), Width = Dim.Fill() };

        Add(agentList, help, queue, _history, _statusLine, _inputLine);

        _app.Keyboard.KeyDown += OnKeyDown;
        _app.Iteration += OnIteration;
        _app.Paste += OnPaste;
        IsRunningChanged += OnIsRunningChanged;
    }

    internal void Quit()
    {
        var working = _agents.WorkingCount;
        if (working > 0)
        {
            var question = working == 1 ? "1 agent is working. Quit? (y/n)" : $"{working} agents are working. Quit? (y/n)";
            if (!QuestionDialog.Ask(_app, question))
            {
                return;
            }
        }

        _app.RequestStop();
    }

    internal void StopOrQuit()
    {
        if (QuitHintIsShowing())
        {
            QuitAtOnce();
            return;
        }

        _agents.Selected?.Stop();
        _quitHintShownAt = _timeProvider.GetTimestamp();
        ShowStatus();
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

    internal void ToggleMe()
    {
        if (_agents.Selected is { } agent)
        {
            _agents.ToggleMuted(agent, Input.Me);
        }
    }

    internal void ToggleOthers()
    {
        if (_agents.Selected is { } agent)
        {
            _agents.ToggleMuted(agent, Input.Others);
        }
    }

    internal void ChooseMicrophone()
    {
        using var dialog = new DevicePickerDialog(_app, _audio);
        _app.Run(dialog);
    }

    internal void SelectPreviousAgent() => _agents.SelectPrevious();

    internal void SelectNextAgent() => _agents.SelectNext();

    internal void Send()
    {
        if (_agents.Selected is { } agent && agent.SendTypedLine(_inputLine.Text))
        {
            _inputLine.Text = string.Empty;
        }
    }

    internal void ClearLineOrStop()
    {
        if (string.IsNullOrEmpty(_inputLine.Text))
        {
            _agents.Selected?.Stop();
        }
        else
        {
            _inputLine.Text = string.Empty;
        }
    }

    internal void ClearQueue() => _agents.Selected?.ClearQueue();

    internal void ScrollHistoryUp() => _history.ScrollUp();

    internal void ScrollHistoryDown() => _history.ScrollDown();

    internal void JumpToNewestHistory() => _history.JumpToNewest();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _app.Keyboard.KeyDown -= OnKeyDown;
            _app.Iteration -= OnIteration;
            _app.Paste -= OnPaste;
            IsRunningChanged -= OnIsRunningChanged;
        }

        base.Dispose(disposing);
    }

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
        if (_audio.NeedsDevicePicker)
        {
            ChooseMicrophone();
        }

        // A double Ctrl+C during the picker has quit Sancho, so nothing more starts.
        if (_quitting)
        {
            return false;
        }

        _audio.Start();
        if (_agents.Agents.Count == 0)
        {
            CreateAgent();
        }

        return false;
    }

    private bool QuitHintIsShowing() =>
        _quitHintShownAt is { } shownAt && _timeProvider.GetElapsedTime(shownAt) < QuitHintDuration;

    private void ShowStatus()
    {
        var groups = new List<IReadOnlyList<(string Text, HistoryLineStyle Style)>>();
        if (_agents.Selected is { } agent)
        {
            groups.Add(InputParts(Input.Me, agent.MeMuted, "Me", "microphone lost", "no microphone"));
            groups.Add(InputParts(Input.Others, agent.OthersMuted, "Others", "playback device lost", "no playback device"));
        }

        if (_agents.Selected?.WorkingFor is { } working)
        {
            groups.Add([($"working {(int)working.TotalMinutes}:{working.Seconds:D2}", HistoryLineStyle.Normal)]);
        }

        if (_transcriber.Download is { } download)
        {
            groups.Add([(StatusLine.DownloadText(download), HistoryLineStyle.Normal)]);
        }
        else if (_transcriber.Problem is { } problem)
        {
            groups.Add([(problem, HistoryLineStyle.Error)]);
        }

        // First, because at 120 columns the meters and the working time leave too little room after them, and a cut hint would hide
        // that the next Ctrl+C quits.
        if (QuitHintIsShowing())
        {
            groups.Insert(0, [("Press Ctrl+C again to quit", HistoryLineStyle.Normal)]);
        }

        var parts = new List<(string Text, HistoryLineStyle Style)>();
        foreach (var group in groups)
        {
            if (parts.Count > 0)
            {
                parts.Add(("   ", HistoryLineStyle.Normal));
            }

            parts.AddRange(group);
        }

        _statusLine.Show(parts);
    }

    // The label and the meter of one input. A lost or missing device is shown in place of the meter.
    private IReadOnlyList<(string Text, HistoryLineStyle Style)> InputParts(Input input, bool muted, string name, string lostText, string missingText)
    {
        var style = input == Input.Me ? HistoryLineStyle.Me : HistoryLineStyle.Others;
        var label = $"{name} {(muted ? "Muted" : "on")} ";
        return _audio.Status(input) switch
        {
            InputStatus.Lost => [(label, style), (lostText, HistoryLineStyle.Error)],
            InputStatus.NoDevice => [(label, style), (missingText, HistoryLineStyle.Dim)],
            _ => [(label + StatusLine.Meter(_audio.Level(input)), style)],
        };
    }

    internal void QuitAtOnce()
    {
        _quitting = true;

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
        }

        ShowStatus();
    }

    private void OnPaste(object? sender, PasteEventArgs e)
    {
        if (e.Handled || !ReferenceEquals(_app.TopRunnableView, this) || !_inputLine.HasFocus)
        {
            return;
        }

        // A TextField keeps only the first line of a paste, and the spec wants the newlines as spaces.
        e.Handled = true;
        _inputLine.InsertText(e.Text.Replace("\r\n", " ").Replace('\n', ' ').Replace('\r', ' ').Replace('\t', ' '), useOldCursorPos: false);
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

        // Handled before the action runs, so the key doesn't reach the input line or Terminal.Gui's default bindings, even after
        // a dialog the action opens returns.
        key.Handled = true;
        run.Invoke(this);
    }
}
