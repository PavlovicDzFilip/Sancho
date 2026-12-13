using System.Text;
using Sancho.Console.Input;

namespace Sancho.Console;

public sealed class Display : IDisposable
{
    internal const int ChatCapacity = 2000;

    private const string EnterAlternateScreen = "\e[?1049h";
    private const string LeaveAlternateScreen = "\e[?1049l";
    private const string HideCursor = "\e[?25l";
    private const string ShowCursor = "\e[?25h";
    private const string ClearScreen = "\e[2J";
    private const string Home = "\e[H";

    private static readonly AgentDescriptor ImplicitAgent = new("agent", 1, "agent");

    private readonly object _renderLock = new();
    private readonly TextWriter _output;
    private readonly Func<(int Width, int Height)> _size;
    private readonly List<AgentPane> _panes = [];
    private readonly List<StyledLine> _emptyChat = [];
    private readonly Dictionary<string, AgentPane> _panesById = new(StringComparer.Ordinal);
    private readonly bool _showRoster;

    private IReadOnlyList<string> _help = [];
    private AgentPane? _selectedPane;
    private int _selectedRowIndex;
    private bool _started;
    private bool _alternateScreen;
    private bool _cursorHidden;
    private bool _disposed;
    private readonly ScrollViewport _agentsViewport = new();
    private readonly ScrollViewport _helpViewport = new();
    private readonly ScrollViewport _emptyChatViewport = new();
    private readonly ScrollViewport _emptyQueueViewport = new();
    private int _lastWidth = -1;
    private int _lastHeight = -1;
    private string[]? _lastFrame;
    private AgentCreationDialog? _creationDialog;
    private SessionRenameDialog? _renameDialog;


    public sealed class HistoryColor
    {
        public static readonly HistoryColor Default = new("\e[0m");
        public static readonly HistoryColor Claude = new("\e[38;5;214m");
        public static readonly HistoryColor Dim = new("\e[38;5;240m");
        public static readonly HistoryColor Error = new("\e[1;31m");
        public static readonly HistoryColor Ok = new("\e[32m");
        public static readonly HistoryColor Warn = new("\e[33m");
        public static readonly HistoryColor Me = new("\e[36m");
        public static readonly HistoryColor Others = new("\e[35m");
        public string Ansi { get; }
        private HistoryColor(string ansi) => Ansi = ansi;
    }


    public readonly record struct TranscriptLine(string Text, HistoryColor? Color = null);

    public Display() : this(
        [ImplicitAgent],
        new ResolvingTextWriter(() => System.Console.Out),
        ProductionSize)
    {
    }

    internal Display(
        TextWriter output,
        Func<(int Width, int Height)> size)
        : this([ImplicitAgent], output, size)
    {
    }


    internal Display(IReadOnlyList<AgentDescriptor> agents, bool showRoster = false) : this(
        agents,
        new ResolvingTextWriter(() => System.Console.Out),
        ProductionSize,
        showRoster: showRoster)
    {
    }

    internal Display(
        IReadOnlyList<AgentDescriptor> agents,
        TextWriter output,
        Func<(int Width, int Height)> size,
        bool showRoster = false)
    {
        _output = output;
        _size = size;
        _showRoster = showRoster;

        foreach (var descriptor in agents)
        {
            if (_panesById.ContainsKey(descriptor.Id))
                throw new ArgumentException($"Duplicate agent id '{descriptor.Id}'.", nameof(agents));

            var pane = new AgentPane(this, descriptor);
            _panes.Add(pane);
            _panesById.Add(pane.Id, pane);
        }

        _selectedPane = _panes.FirstOrDefault();
    }

    public HistoryPanel History => SelectedPane.History;
    public TranscriptPanel Transcript => SelectedPane.Transcript;


    public InputPanel InputRow => SelectedPane.InputRow;


    internal bool ShowRoster => _showRoster;

    internal bool HasAgents => _panes.Count > 0;

    internal bool CanAddAgent(string id)
    {
        lock (_renderLock)
            return !_panesById.ContainsKey(id);
    }

    internal bool IsNewAgentSelected => _showRoster && _selectedRowIndex == _panes.Count;

    internal AgentCreationDialog? CreationDialog => _creationDialog;

    internal SessionRenameDialog? RenameDialog => _renameDialog;

    internal void SetCreationDialog(AgentCreationDialog? dialog)
    {
        lock (_renderLock)
        {
            _creationDialog = dialog;
            RepaintLocked();
        }
    }

    internal void SetRenameDialog(SessionRenameDialog? dialog)
    {
        lock (_renderLock)
        {
            _renameDialog = dialog;
            RepaintLocked();
        }
    }

    internal void RenameAgent(string agentId, string displayName)
    {
        lock (_renderLock)
        {
            PaneFor(agentId).Rename(displayName);
            RepaintLocked();
        }
    }


    internal IReadOnlyList<string> LastFrame => _lastFrame ?? [];


    internal ScrollViewport ChatViewport => SelectedPane.ChatViewport;


    internal ScrollViewport QueueViewport => SelectedPane.QueueViewport;


    internal int ChatLinesFolded => SelectedPane.ChatFold.LinesFolded;


    internal IReadOnlyList<StyledLine> LastRenderedChat => SelectedPane.LastRenderedChat ?? [];


    internal IReadOnlyList<string> AgentIds => _panes.Select(pane => pane.Id).ToArray();


    internal string SelectedAgentId
    {
        get
        {
            lock (_renderLock)
                return _selectedPane?.Id ?? "";
        }
    }

    internal static string FormatLine(string text, HistoryColor color)
        => $"{color.Ansi}{text}{HistoryColor.Default.Ansi}";


    internal void AppendLine(string agentId, string text, HistoryColor? color = null)
        => PaneFor(agentId).History.AppendLine(text, color);

    internal void AppendToolCall(string agentId, ToolCallSummary summary)
        => PaneFor(agentId).History.AppendToolCall(summary);

    internal void SetTranscript(
        string agentId,
        IReadOnlyList<TranscriptLine> queued,
        string? currentDelta,
        string? hint,
        HistoryColor? hintColor)
        => PaneFor(agentId).Transcript.Set(queued, currentDelta, hint, hintColor);

    internal void ClearTranscript(string agentId)
        => PaneFor(agentId).Transcript.Clear();

    internal void SetStatus(string agentId, string text, HistoryColor color)
        => PaneFor(agentId).Transcript.SetStatus(text, color);

    internal void SetInputAvailable(string agentId, bool available)
        => PaneFor(agentId).InputRow.SetAvailable(available);

    internal void SetAgentRow(string agentId, AgentRowState state)
    {
        var pane = PaneFor(agentId);
        lock (_renderLock)
        {
            if (pane.RowState == state)
                return;

            pane.RowState = state;
            if (_showRoster)
                RepaintLocked();
        }
    }


    internal void SelectAgent(string id)
    {
        lock (_renderLock)
        {
            _selectedPane = PaneFor(id);
            _selectedRowIndex = _panes.IndexOf(_selectedPane);
            RepaintLocked();
        }
    }

    internal void AddAgent(AgentDescriptor descriptor)
    {
        lock (_renderLock)
        {
            if (_panesById.ContainsKey(descriptor.Id))
                throw new ArgumentException($"Duplicate agent id '{descriptor.Id}'.", nameof(descriptor));

            var pane = new AgentPane(this, descriptor);
            if (descriptor.ParentId is { } parentId)
            {
                var parent = PaneFor(parentId);
                var parentIndex = _panes.IndexOf(parent);
                var insertIndex = parentIndex + 1;
                while (insertIndex < _panes.Count && _panes[insertIndex].ParentId == parentId)
                    insertIndex++;

                _panes.Insert(insertIndex, pane);
                _selectedRowIndex = _panes.IndexOf(SelectedPane);
            }
            else
            {
                _panes.Add(pane);
                _selectedPane = pane;
                _selectedRowIndex = _panes.Count - 1;
            }

            _panesById.Add(pane.Id, pane);
            if (_started)
                RepaintLocked();
        }
    }

    internal void RemoveAgent(string id, string fallbackSelectedId)
    {
        lock (_renderLock)
        {
            if (!_panesById.Remove(id, out var pane))
                return;

            _panes.Remove(pane);
            if (ReferenceEquals(_selectedPane, pane))
            {
                _selectedPane = _panesById.GetValueOrDefault(fallbackSelectedId)
                                ?? _panes.FirstOrDefault();
            }

            _selectedRowIndex = _selectedPane is null
                ? _panes.Count
                : _panes.IndexOf(_selectedPane);
            if (_started)
                RepaintLocked();
        }
    }

    internal void AppendEmptyLine(string text, HistoryColor? color = null)
    {
        lock (_renderLock)
        {
            _emptyChat.Add(new StyledLine(text, color?.Ansi));
            RepaintLocked();
        }
    }


    internal void SelectNextAgent()
    {
        lock (_renderLock)
        {
            if (_panes.Count < 2)
                return;

            var current = _panes.IndexOf(SelectedPane);
            var next = current < 0 || current == _panes.Count - 1 ? 0 : current + 1;
            _selectedPane = _panes[next];
            _selectedRowIndex = next;
            RepaintLocked();
        }
    }


    public void Start(IReadOnlyList<string> help)
    {
        lock (_renderLock)
        {
            if (_disposed)
                return;

            _help = help.ToArray();
            try
            {
                WriteRaw(EnterAlternateScreen);
                _alternateScreen = true;
                WriteRaw(HideCursor);
                _cursorHidden = true;
                WriteRaw(ClearScreen);
                WriteRaw(Home);
                _started = true;
                _lastWidth = -1;
                _lastHeight = -1;
                _lastFrame = null;
                RepaintLocked();
            }
            catch (Exception ex) when (IsTerminalIo(ex))
            {
                TryRestoreScreen();
            }
        }
    }


    public void Complete()
    {
        lock (_renderLock)
        {
            if (_disposed)
                return;
            TryRestoreScreen();
        }
    }

    public void Dispose()
    {
        lock (_renderLock)
        {
            if (_disposed)
                return;
            _disposed = true;
            TryRestoreScreen();
        }
    }


    internal void Scroll(ScrollTarget target, ScrollUnit unit, ScrollDirection direction)
    {
        lock (_renderLock)
        {
            var pane = SelectedPane;


#pragma warning disable CS8524
            var viewport = target switch
            {
                ScrollTarget.Chat => pane.ChatViewport,
                ScrollTarget.Queue => pane.QueueViewport
            };
            Action scroll = unit switch
            {
                ScrollUnit.Line => () => viewport.ScrollLine(direction),
                ScrollUnit.Page => () => viewport.ScrollPage(direction)
            };
#pragma warning restore CS8524
            scroll();
            RepaintLocked();
        }
    }


    private AgentPane SelectedPane => _selectedPane ?? throw new InvalidOperationException("No agent selected.");

    private AgentPane PaneFor(string agentId)
        => _panesById.TryGetValue(agentId, out var pane)
            ? pane
            : throw new ArgumentOutOfRangeException(nameof(agentId), agentId, "Unknown agent id.");

    private bool IsSelected(AgentPane pane) => ReferenceEquals(_selectedPane, pane);

    private string? _microphone;
    private string? _systemOutput;
    private string? _audioStatus;
    private string? _renderedAudioStatus;

    internal void SetAudioDevice(bool microphone, string? name)
    {
        lock (_renderLock)
        {
            if (microphone)
                _microphone = name is null ? null : $"Mic: {name}";
            else
                _systemOutput = name;

            _audioStatus = _microphone is null || _systemOutput is null
                ? _microphone ?? _systemOutput
                : $"{_microphone}  {_systemOutput}";
        }
    }

    internal void Refresh()
    {
        lock (_renderLock)
        {
            if (_started && !_disposed &&
                (_size() != (_lastWidth, _lastHeight) || _audioStatus != _renderedAudioStatus))
                RepaintLocked();
        }
    }

    private void RepaintLocked()
    {
        if (!_started || _disposed)
            return;

        var (width, height) = _size();
        if (width <= 0 || height <= 0)
            return;

        try
        {
            if (width != _lastWidth || height != _lastHeight)
            {
                _lastWidth = width;
                _lastHeight = height;
                _lastFrame = null;
                WriteRaw(ClearScreen);
                WriteRaw(Home);
            }

            _renderedAudioStatus = _audioStatus;
            var pane = _selectedPane;
            var state = pane is null ? BuildEmptyStateLocked() : BuildStateLocked(pane);
            var rows = WorkspaceView.Render(state, width, height, out var cachesRefreshed);
            if (pane is not null && cachesRefreshed)
            {
                pane.ChatAppended = 0;
                pane.ChatTrimmed = 0;
                pane.QueueAppended = 0;
                pane.QueueTrimmed = 0;
            }

            DiffWrite(rows);
            _lastFrame = rows.ToArray();
            pane?.LastRenderedChat = state.Chat;
        }
        catch (Exception ex) when (IsTerminalIo(ex))
        {
            TryRestoreScreen();
        }
    }

    private void DiffWrite(IReadOnlyList<string> rows)
    {
        for (var i = 0; i < rows.Count; i++)
        {
            if (_lastFrame is not null && i < _lastFrame.Length && _lastFrame[i] == rows[i])
                continue;

            WriteRaw($"\e[{i + 1};1H");
            WriteRaw("\e[K");
            WriteRaw(rows[i]);
        }
    }

    private WorkspaceState BuildStateLocked(AgentPane pane)
        => new(
            pane.History.Lines,
            pane.Transcript.QueueSnapshot(),
            pane.Transcript.CurrentDelta,
            pane.Transcript.HintText,
            pane.Transcript.HintAnsi,
            _audioStatus is null ? pane.Transcript.StatusText : $"{pane.Transcript.StatusText}  {_audioStatus}",
            pane.Transcript.StatusAnsi,
            _help,
            pane.ChatViewport,
            pane.QueueViewport,
            pane.ChatAppended,
            pane.ChatTrimmed,
            pane.QueueAppended,
            pane.QueueTrimmed,
            pane.ChatFold,
            pane.QueueFold,
            pane.InputRow.Draft,
            pane.InputRow.Available,
            Roster: BuildRosterLinesLocked(),
            ShowRoster: _showRoster,
            AgentsViewport: _agentsViewport,
            HelpViewport: _helpViewport,
            CreationDialog: _creationDialog,
            RenameDialog: _renameDialog);

    private WorkspaceState BuildEmptyStateLocked()
        => new(
            _emptyChat, [], null, null, null, _audioStatus, null, _help,
            _emptyChatViewport,
            _emptyQueueViewport,
            Roster: BuildRosterLinesLocked(),
            ShowRoster: _showRoster,
            AgentsViewport: _agentsViewport,
            HelpViewport: _helpViewport,
            CreationDialog: _creationDialog,
            RenameDialog: _renameDialog);


    private StyledLine[] BuildRosterLinesLocked()
    {
        if (!_showRoster)
            return [];

        return _panes.Select((pane, index) =>
        {
            var marker = _selectedRowIndex == index ? "▸" : " ";
            var mic = pane.RowState.MicMuted ? "🔇" : "🎤";
#pragma warning disable CS8524
            var others = pane.RowState.Others switch
            {
                OthersSubscription.NotSubscribed => "",
                OthersSubscription.Live => " 🔊",
                OthersSubscription.Muted => " 🔇"
            };
#pragma warning restore CS8524
            var agentLabel = pane.ParentId is null
                ? $"{pane.DisplayName} {mic}{others}"
                : $"  - subagent {pane.DisplayName}";
            return new StyledLine($"{marker}{agentLabel}");
        }).ToArray();
    }

    private void TryRestoreScreen()
    {
        try
        {
            if (_cursorHidden)
            {
                WriteRaw(ShowCursor);
                _cursorHidden = false;
            }

            if (_alternateScreen)
            {
                WriteRaw(LeaveAlternateScreen);
                _alternateScreen = false;
            }

            _started = false;
        }
        catch (Exception ex) when (IsTerminalIo(ex))
        {
            _cursorHidden = false;
            _alternateScreen = false;
            _started = false;
        }
    }

    private void WriteRaw(string text) => _output.Write(text);

    private static bool IsTerminalIo(Exception ex)
        => ex is IOException or ObjectDisposedException or NotSupportedException;

    private static (int Width, int Height) ProductionSize()
    {
        try
        {
            return (System.Console.WindowWidth, System.Console.WindowHeight);
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
        {
            return (0, 0);
        }
    }


    public sealed class HistoryPanel
    {
        private const string ToolCallLabel = "🔧 Tool Call";

        private readonly Display _display;
        private readonly AgentPane _pane;

        internal HistoryPanel(Display display, AgentPane pane) => (_display, _pane) = (display, pane);


        internal IReadOnlyList<StyledLine> Lines => _pane.ChatLines;

        internal IReadOnlyList<StyledLine> Snapshot()
        {
            lock (_display._renderLock)
                return _pane.ChatLines.ToArray();
        }


        public void AppendLine(string text, HistoryColor? color = null)
            => AppendStyled(new StyledLine(text, (color ?? HistoryColor.Default).Ansi));


        internal void AppendToolCall(ToolCallSummary summary)
        {
            var tail = ToolCallTail(summary);
            var text = ToolCallHead(summary) + tail;
            AppendStyled(new StyledLine(text, HistoryColor.Dim.Ansi, new FoldHint(tail)));
        }

        private static string ToolCallHead(ToolCallSummary summary)
            => (summary.Name, summary.Preview) switch
            {
                ("", _) => ToolCallLabel,
                (var name, "") => $"{ToolCallLabel} {name}",
                (var name, var preview) => $"{ToolCallLabel} {name}: {preview}"
            };

        private static string ToolCallTail(ToolCallSummary summary)
        {
            var tail = summary.UseCount > 1 ? $" (+{summary.UseCount - 1})" : "";
            return summary.Failed ? tail + " ✗" : tail;
        }

        private void AppendStyled(StyledLine styled)
        {
            lock (_display._renderLock)
            {
                _pane.ChatLines.Add(styled);
                _pane.ChatAppended++;
                while (_pane.ChatLines.Count > ChatCapacity)
                {
                    _pane.ChatLines.RemoveAt(0);
                    _pane.ChatTrimmed++;
                    _pane.ChatFold.NoteTrimmed();
                }

                if (_display.IsSelected(_pane))
                    _display.RepaintLocked();
            }
        }
    }


    public sealed class TranscriptPanel
    {
        private readonly Display _display;
        private readonly AgentPane _pane;

        internal TranscriptPanel(Display display, AgentPane pane) => (_display, _pane) = (display, pane);


        internal string? LastHint => _pane.HintText;


        internal string? LastStatus => _pane.StatusText;

        internal string? CurrentDelta => _pane.CurrentDelta;
        internal string? HintText => _pane.HintText;
        internal string? HintAnsi => _pane.HintColor?.Ansi;
        internal string? StatusText => _pane.StatusText;
        internal string? StatusAnsi => _pane.StatusColor?.Ansi;

        internal IReadOnlyList<StyledLine> QueueSnapshot() => _pane.QueueSnapshot;


        public void Set(
            IReadOnlyList<TranscriptLine> queued,
            string? currentDelta,
            string? hint = null,
            HistoryColor? hintColor = null)
        {
            lock (_display._renderLock)
            {
                _pane.CurrentDelta = currentDelta;
                _pane.HintText = hint;
                _pane.HintColor = hintColor;

                var snapshot = queued
                    .Select(line => new StyledLine(line.Text, line.Color?.Ansi))
                    .ToArray();
                var (appended, trimmed) = CountQueueChange(_pane.QueueSnapshot, snapshot);
                _pane.QueueAppended += appended;
                _pane.QueueTrimmed += trimmed;
                _pane.QueueSnapshot = snapshot;

                if (_display.IsSelected(_pane))
                    _display.RepaintLocked();
            }
        }


        public void SetStatus(string text, HistoryColor color)
        {
            lock (_display._renderLock)
            {
                _pane.StatusText = text;
                _pane.StatusColor = color;

                if (_display.IsSelected(_pane))
                    _display.RepaintLocked();
            }
        }

        public void Clear() => Set([], null);


        internal static IReadOnlyList<string> ComposeContent(
            IReadOnlyList<TranscriptLine> queued,
            string? currentDelta,
            string? hint,
            HistoryColor? hintColor,
            int width)
        {
            var neutral = queued
                .Select(line => new StyledLine(line.Text, line.Color?.Ansi))
                .ToArray();
            var hintAnsi = hintColor?.Ansi ?? HistoryColor.Dim.Ansi;
            return WorkspaceView.ComposeQueueRows(neutral, currentDelta, hint, hintAnsi, width)
                .Select(row => row.Ansi is null
                    ? row.Text
                    : $"{row.Ansi}{row.Text}{HistoryColor.Default.Ansi}")
                .ToList();
        }

        private static (int Appended, int Trimmed) CountQueueChange(
            IReadOnlyList<StyledLine> previous, StyledLine[] current)
        {
            var max = Math.Min(previous.Count, current.Length);
            var retained = 0;
            for (var length = max; length > 0; length--)
            {
                var matches = true;
                for (var i = 0; i < length; i++)
                {
                    if (previous[previous.Count - length + i] != current[i])
                    {
                        matches = false;
                        break;
                    }
                }

                if (matches)
                {
                    retained = length;
                    break;
                }
            }

            return (current.Length - retained, previous.Count - retained);
        }
    }


    public sealed class InputPanel
    {
        private readonly Display _display;
        private readonly AgentPane _pane;

        internal InputPanel(Display display, AgentPane pane) => (_display, _pane) = (display, pane);


        internal string Draft
        {
            get
            {
                lock (_display._renderLock)
                    return _pane.Draft.Text;
            }
        }


        internal bool Available
        {
            get
            {
                lock (_display._renderLock)
                    return _pane.Available;
            }
        }


        internal string? PendingText
        {
            get
            {
                lock (_display._renderLock)
                    return _pane.Draft.PendingText;
            }
        }

        internal void Append(char character) => MutateLocked(() => _pane.Draft.Append(character));

        internal void RemoveLastCharacter() => MutateLocked(_pane.Draft.RemoveLastCharacter);

        internal void Clear() => MutateLocked(_pane.Draft.Clear);

        internal void SetAvailable(bool available) => MutateLocked(() => _pane.Available = available);

        private void MutateLocked(Action mutate)
        {
            lock (_display._renderLock)
            {
                mutate();
                if (_display.IsSelected(_pane))
                    _display.RepaintLocked();
            }
        }
    }


    private sealed class ResolvingTextWriter(Func<TextWriter> resolve) : TextWriter
    {
        public override Encoding Encoding => resolve().Encoding;
        public override void Write(char value) => resolve().Write(value);
        public override void Write(string? value) => resolve().Write(value);
        public override void WriteLine(string? value) => resolve().WriteLine(value);
        public override void Flush() => resolve().Flush();
    }
}