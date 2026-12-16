using Sancho.Agents;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.Input;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Sancho.UI;

internal sealed class RenameAgentDialog : Dialog
{
    private readonly IApplication _app;
    private readonly AgentList _agents;
    private readonly Agent _agent;
    private readonly TextField _name;
    private readonly Label _error;

    public RenameAgentDialog(IApplication app, AgentList agents, Agent agent)
    {
        _app = app;
        _agents = agents;
        _agent = agent;
        Title = "Rename agent";
        Width = Dim.Percent(60);
        Height = Dim.Auto();

        _name = new TextField { X = 0, Y = 0, Width = Dim.Fill(), Text = agent.Name };
        _error = new Label { X = 0, Y = 1, Width = Dim.Fill() };
        _error.TextFormatter.WordWrap = false;
        _error.SetScheme(new Scheme(new Attribute(new Color(ColorName16.Red), Color.None)));
        var hint = new Label { X = 0, Y = 2, Width = Dim.Fill(), Text = "Enter: rename   Esc: cancel" };
        Add(_name, _error, hint);

        _app.Keyboard.KeyDown += OnKeyDown;
    }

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
        if (key.Handled || !ReferenceEquals(_app.TopRunnableView, this))
        {
            return;
        }

        if (key == Key.Enter)
        {
            key.Handled = true;
            if (_agents.TryRename(_agent, _name.Text, out var error))
            {
                RequestStop();
            }
            else
            {
                _error.Text = error;
            }
        }
        else if (key == Key.Esc)
        {
            key.Handled = true;
            RequestStop();
        }
    }
}
