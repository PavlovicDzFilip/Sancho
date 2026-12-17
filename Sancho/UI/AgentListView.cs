using System.Collections.ObjectModel;
using Sancho.Agents;
using Terminal.Gui.App;
using Terminal.Gui.Drawing;
using Terminal.Gui.ViewBase;
using Terminal.Gui.Views;
using Attribute = Terminal.Gui.Drawing.Attribute;

namespace Sancho.UI;

internal sealed class AgentListView : FrameView
{
    private readonly AgentList _agents;
    private readonly ListView _list;
    private bool _rendering;

    public AgentListView(AgentList agents)
    {
        _agents = agents;
        Title = "Agents";
        CanFocus = false;
        _list = new ListView { CanFocus = false, Width = Dim.Fill(), Height = Dim.Fill() };
        _list.ValueChanged += OnValueChanged;
        _list.RowRender += OnRowRender;
        Add(_list);
        _agents.Changed += ShowAgents;
        ShowAgents();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _agents.Changed -= ShowAgents;
        }

        base.Dispose(disposing);
    }

    private void ShowAgents()
    {
        var agents = _agents.Agents.ToList();
        _rendering = true;

        // SetSource resets the selection and raises ValueChanged, which is not a click, so the guard ignores it.
        _list.SetSource(new ObservableCollection<string>(agents.Select(RowText)));
        _list.SelectedItem = _agents.Selected is { } selected ? agents.IndexOf(selected) : null;
        _rendering = false;
    }

    private string RowText(Agent agent)
    {
        var text = $"{agent.Name} ({agent.Provider.Name})";
        if (agent.IsWorking)
        {
            text += " ⚙";
        }

        if (agent.HasUnseenOutput && agent != _agents.Selected)
        {
            text += " •";
        }

        if (agent.MeMuted)
        {
            text += " ⊘";
        }

        if (agent.InMeetingMode)
        {
            text += " ♫";
        }

        return text;
    }

    private void OnValueChanged(object? sender, ValueChangedEventArgs<int?> e)
    {
        if (!_rendering && e.NewValue is { } index && _agents.Agents.ElementAtOrDefault(index) is { } agent)
        {
            _agents.Select(agent);
        }
    }

    private void OnRowRender(object? sender, ListViewRowEventArgs e)
    {
        if (_agents.Agents.ElementAtOrDefault(e.Row) is not { IsUnavailable: true })
        {
            return;
        }

        // The selected row keeps its highlight colours; only the foreground turns red.
        var baseline = _list.GetAttributeForRole(e.Row == _list.SelectedItem ? VisualRole.Active : VisualRole.Normal);
        e.RowAttribute = new Attribute(new Color(ColorName16.Red), baseline.Background, baseline.Style);
    }
}
