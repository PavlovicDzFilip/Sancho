using System.Text;
using Sancho.Console.Input;

namespace Sancho.Console;

/// <summary>Whether the surface owns the alternate screen or writes a plain stream.</summary>
internal enum OutputMode
{
    Interactive,
    Plain,
}

/// <summary>
/// The run's display facade: it owns the panes, selection, focus, the output
/// mode, the alternate-screen lifecycle and the per-row diff writer. The
/// orchestrator pushes per-agent state here; this type never calls back into
/// orchestration. Panel geometry belongs to <see cref="WorkspaceView"/>.
/// </summary>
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
    private readonly Func<bool> _ansiSupported;
    private readonly PlainOutput _plain;
    private readonly List<AgentPane> _panes = [];
    private readonly List<StyledLine> _emptyChat = [];
    private readonly Dictionary<string, AgentPane> _panesById = new(StringComparer.Ordinal);
    private readonly bool _showRoster;

    private OutputMode _mode;
    private IReadOnlyList<string> _help = [];
    private AgentPane _selectedPane = null!;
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

    // ── Value objects ─────────────────────────────────────────────

    public sealed class HistoryColor
    {
        public static readonly HistoryColor Default = new("\e[0m");
        public static readonly HistoryColor Claude = new("\e[38;5;214m");
        public static readonly HistoryColor Dim = new("\e[38;5;240m");
        public static readonly HistoryColor Error = new("\e[1;31m"); // bold red — fatal failures
        public static readonly HistoryColor Ok = new("\e[32m");       // green — healthy state
        public static readonly HistoryColor Warn = new("\e[33m");     // yellow — transient issues
        public static readonly HistoryColor Me = new("\e[36m");       // cyan — the user's microphone
        public static readonly HistoryColor Others = new("\e[35m");   // magenta — system output
        public string Ansi { get; }
        private HistoryColor(string ansi) => Ansi = ansi;
    }

    /// <summary>
    /// One queued transcript line plus the speaker styling to render it with.
    /// <see cref="Color"/> is <c>null</c> outside meeting mode and whenever the
    /// output path is plain, in which case the line renders uncoloured.
    /// </summary>
    public readonly record struct TranscriptLine(string Text, HistoryColor? Color = null);

    public Display() : this(
        [ImplicitAgent],
        new ResolvingTextWriter(() => System.Console.Out),
        ProductionSize,
        System.Console.IsOutputRedirected ? OutputMode.Plain : OutputMode.Interactive)
    {
    }

    internal Display(
        TextWriter output,
        Func<(int Width, int Height)> size,
        OutputMode mode,
        Func<bool>? ansiSupported = null)
        : this([ImplicitAgent], output, size, mode, ansiSupported)
    {
    }

    /// <summary>
    /// The descriptor overload used by Program to build the panes.
    /// <paramref name="showRoster"/> renders their rows in the left panel.
    /// </summary>
    internal Display(IReadOnlyList<AgentDescriptor> agents, bool showRoster = false) : this(
        agents,
        new ResolvingTextWriter(() => System.Console.Out),
        ProductionSize,
        System.Console.IsOutputRedirected ? OutputMode.Plain : OutputMode.Interactive,
        showRoster: showRoster)
    {
    }

    internal Display(
        IReadOnlyList<AgentDescriptor> agents,
        TextWriter output,
        Func<(int Width, int Height)> size,
        OutputMode mode,
        Func<bool>? ansiSupported = null,
        bool showRoster = false)
    {
        _output = output;
        _size = size;
        _mode = mode;
        _showRoster = showRoster;
        _ansiSupported = ansiSupported ?? WorkspaceView.IsTerminalAnsiCapable;
        _plain = new PlainOutput(output);

        foreach (var descriptor in agents)
        {
            if (_panesById.ContainsKey(descriptor.Id))
                throw new ArgumentException($"Duplicate agent id '{descriptor.Id}'.", nameof(agents));

            var pane = new AgentPane(this, descriptor);
            _panes.Add(pane);
            _panesById.Add(pane.Id, pane);
        }

        _selectedPane = _panes.FirstOrDefault()!;
    }

    public HistoryPanel History => SelectedPane.History;
    public TranscriptPanel Transcript => SelectedPane.Transcript;

    /// <summary>
    /// The selected pane's single draft and its availability. Named
    /// <c>InputRow</c> rather than <c>Input</c> so it does not shadow the
    /// <c>Sancho.Console.Input</c> namespace the facade already imports.
    /// </summary>
    public InputPanel InputRow => SelectedPane.InputRow;

    /// <summary>True when the run writes the plain line stream instead of the workspace.</summary>
    internal bool IsPlain => _mode == OutputMode.Plain;

    /// <summary>True when a roster exists and the Agents panel can receive focus.</summary>
    internal bool ShowRoster => _showRoster;

    internal bool HasAgents => _panes.Count > 0;

    internal bool CanAddAgent(string id)
    {
        lock (_renderLock)
            return !_panesById.ContainsKey(id);
    }

    internal bool IsNewAgentSelected => _showRoster && _selectedRowIndex == _panes.Count;

    internal AgentCreationDialog? CreationDialog => _creationDialog;

    internal void SetCreationDialog(AgentCreationDialog? dialog)
    {
        lock (_renderLock)
        {
            _creationDialog = dialog;
            RepaintLocked();
        }
    }

    /// <summary>The last rendered frame (test seam; empty before the first frame).</summary>
    internal IReadOnlyList<string> LastFrame => _lastFrame ?? [];

    /// <summary>The selected pane's chat scroll state (test seam).</summary>
    internal ScrollViewport ChatViewport => SelectedPane.ChatViewport;

    /// <summary>The selected pane's queue scroll state (test seam).</summary>
    internal ScrollViewport QueueViewport => SelectedPane.QueueViewport;

    /// <summary>Raw chat lines folded so far in the selected pane (test seam).</summary>
    internal int ChatLinesFolded => SelectedPane.ChatFold.LinesFolded;

    /// <summary>The chat list handed to the last render (test seam; the retained list itself).</summary>
    internal IReadOnlyList<StyledLine> LastRenderedChat => SelectedPane.LastRenderedChat ?? [];

    /// <summary>The ordered pane ids (test seam and future roster surface).</summary>
    internal IReadOnlyList<string> AgentIds => _panes.Select(pane => pane.Id).ToArray();

    /// <summary>
    /// The one selected pane's id; the orchestrator targets this agent. Takes
    /// the render lock so P1's quit-arm path can read it without inverting the
    /// documented lock order.
    /// </summary>
    internal string SelectedAgentId
    {
        get
        {
            lock (_renderLock)
                return _selectedPane?.Id ?? "";
        }
    }

    /// <summary>The focus ring's current panel; selection is separate (P3 renders it).</summary>
    internal FocusPanel Focus { get; private set; } = FocusPanel.Normal;

    /// <summary>Moves focus and repaints; the panel is modal while focused.</summary>
    internal void SetFocus(FocusPanel focus)
    {
        lock (_renderLock)
        {
            Focus = focus;
            RepaintLocked();
        }
    }

    internal static string FormatLine(string text, HistoryColor color)
        => $"{color.Ansi}{text}{HistoryColor.Default.Ansi}";

    // ── Push API (orchestration → display) ───────────────────────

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

    internal void SetStatus(string agentId, string text, string plainText, HistoryColor color)
        => PaneFor(agentId).Transcript.SetStatus(text, plainText, color);

    internal void SetInputAvailable(string agentId, bool available)
        => PaneFor(agentId).InputRow.SetAvailable(available);

    internal void SetAgentRow(string agentId, AgentRowState state)
    {
        var pane = PaneFor(agentId);
        lock (_renderLock)
        {
            var statusChanged = pane.RowState.Status != state.Status;
            pane.RowState = state;
            if (_showRoster)
                RepaintLocked();
        }
    }

    /// <summary>The one selection mutation; the next frame reads the selected pane.</summary>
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
            _panes.Add(pane);
            _panesById.Add(pane.Id, pane);
            _selectedPane = pane;
            _selectedRowIndex = _panes.Count - 1;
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
                    ?? _panes.FirstOrDefault()!;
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

    /// <summary>Moves the selection one row newer; clamps at the end.</summary>
    internal void SelectNextAgent() => SelectRelative(1);

    /// <summary>Moves the selection one row older; clamps at the start.</summary>
    internal void SelectPreviousAgent() => SelectRelative(-1);

    internal void ScrollFocusedPanel(ScrollUnit unit, ScrollDirection direction)
    {
        lock (_renderLock)
        {
#pragma warning disable CS8524
            var viewport = Focus switch
            {
                FocusPanel.Agents => _agentsViewport,
                FocusPanel.Help => _helpViewport,
                FocusPanel.Normal => null,
            };
#pragma warning restore CS8524
            if (viewport is null)
                return;
            if (unit == ScrollUnit.Line)
                viewport.ScrollLine(direction);
            else
                viewport.ScrollPage(direction);
            RepaintLocked();
        }
    }

    private void SelectRelative(int delta)
    {
        lock (_renderLock)
        {
            var next = Math.Clamp(_selectedRowIndex + delta, 0, _panes.Count);
            if (next == _selectedRowIndex)
                return;

            _selectedRowIndex = next;
            if (next < _panes.Count)
                _selectedPane = _panes[next];
            if (_showRoster)
                _agentsViewport.Reveal(next < _panes.Count ? next * 2 : _panes.Count * 2);
            RepaintLocked();
        }
    }

    // ── Lifecycle ────────────────────────────────────────────────

    /// <summary>
    /// Starts the surface. Plain mode writes the help lines once; interactive
    /// mode enters the alternate screen and paints the first frame. A terminal
    /// that cannot do ANSI degrades to plain before any frame bytes and replays
    /// the retained help and chat exactly once.
    /// </summary>
    public void Start(IReadOnlyList<string> help)
    {
        lock (_renderLock)
        {
            if (_disposed)
                return;

            _help = help.ToArray();
            if (IsPlain)
            {
                _plain.Help(_help);
                return;
            }

            if (!_ansiSupported())
            {
                DegradeBeforeFrames();
                return;
            }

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
                _mode = OutputMode.Plain;
                TryRestoreScreen();
            }
        }
    }

    /// <summary>Leaves the alternate screen and writes the farewell exactly once.</summary>
    public void Complete()
    {
        lock (_renderLock)
        {
            if (_disposed)
                return;
            TryRestoreScreen();
            _plain.Done();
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

    // ── Scrolling ────────────────────────────────────────────────

    /// <summary>Moves the selected pane's view, then repaints; mute and turn state are untouched.</summary>
    internal void Scroll(ScrollTarget target, ScrollUnit unit, ScrollDirection direction)
    {
        lock (_renderLock)
        {
            var pane = SelectedPane;

            // CS8524 only guards unnamed enum values; every named case stays
            // exhaustive and CS8509 remains an error.
#pragma warning disable CS8524
            var viewport = target switch
            {
                ScrollTarget.Chat => pane.ChatViewport,
                ScrollTarget.Queue => pane.QueueViewport,
            };
            Action scroll = unit switch
            {
                ScrollUnit.Line => () => viewport.ScrollLine(direction),
                ScrollUnit.Page => () => viewport.ScrollPage(direction),
            };
#pragma warning restore CS8524
            scroll();
            RepaintLocked();
        }
    }

    // ── Rendering ────────────────────────────────────────────────

    private AgentPane SelectedPane => _selectedPane;

    private AgentPane PaneFor(string agentId)
        => _panesById.TryGetValue(agentId, out var pane)
            ? pane
            : throw new ArgumentOutOfRangeException(nameof(agentId), agentId, "Unknown agent id.");

    private bool IsSelected(AgentPane pane) => ReferenceEquals(_selectedPane, pane);

    private void RepaintLocked()
    {
        if (IsPlain || !_started || _disposed)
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

            var pane = _selectedPane;
            var state = pane is null ? BuildEmptyStateLocked() : BuildStateLocked(pane);
            var rows = WorkspaceView.Render(state, width, height, ansi: true, out var cachesRefreshed);
            if (pane is not null && cachesRefreshed)
            {
                pane.ChatAppended = 0;
                pane.ChatTrimmed = 0;
                pane.QueueAppended = 0;
                pane.QueueTrimmed = 0;
            }

            DiffWrite(rows);
            _lastFrame = rows.ToArray();
            if (pane is not null)
                pane.LastRenderedChat = state.Chat;
        }
        catch (Exception ex) when (IsTerminalIo(ex))
        {
            // Bytes may already be on screen: switch to the plain contract
            // without replaying them, so no line is printed twice.
            _mode = OutputMode.Plain;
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
            pane.Transcript.StatusText,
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
            NewAgentSelected: IsNewAgentSelected,
            Focus: Focus,
            AgentsViewport: _agentsViewport,
            HelpViewport: _helpViewport,
            CreationDialog: _creationDialog);

    private WorkspaceState BuildEmptyStateLocked()
        => new(
            _emptyChat, [], null, null, null, null, null, _help,
            _emptyChatViewport,
            _emptyQueueViewport,
            Roster: BuildRosterLinesLocked(),
            ShowRoster: _showRoster,
            NewAgentSelected: IsNewAgentSelected,
            Focus: Focus,
            AgentsViewport: _agentsViewport,
            HelpViewport: _helpViewport,
            CreationDialog: _creationDialog);

    /// <summary>
    /// Two lines per agent: identity/status, then independent mic/Others gates.
    /// </summary>
    private IReadOnlyList<StyledLine> BuildRosterLinesLocked()
    {
        if (!_showRoster)
            return [];

        return _panes.SelectMany((pane, index) =>
        {
            var marker = _selectedRowIndex == index ? "▸" : " ";
            // CS8524 only guards unnamed enum values; every named case stays
            // exhaustive and a newly added case still fails CS8509.
#pragma warning disable CS8524
            var glyph = pane.RowState.Status switch
            {
                AgentStatus.Ready => "●",
                AgentStatus.Working => "…",
                AgentStatus.Error => "!",
                AgentStatus.Stopped => "■",
            };
#pragma warning restore CS8524
            var mic = pane.RowState.MicMuted ? "🔇" : "🎤";
#pragma warning disable CS8524
            var others = pane.RowState.Others switch
            {
                OthersSubscription.NotSubscribed => "–",
                OthersSubscription.Live => "🔊",
                OthersSubscription.Muted => "🔇",
            };
#pragma warning restore CS8524
#pragma warning disable CS8524
            var statusWord = pane.RowState.Status switch
            {
                AgentStatus.Ready => "Ready",
                AgentStatus.Working => "Working",
                AgentStatus.Error => "Error",
                AgentStatus.Stopped => "Stopped",
            };
#pragma warning restore CS8524
            return new[]
            {
                new StyledLine($"{marker}{pane.Number} {pane.DisplayName} {glyph}"),
                new StyledLine($" {mic} {others} {statusWord}", "\e[2m"),
            };
        }).ToArray();
    }

    private void DegradeBeforeFrames()
    {
        _mode = OutputMode.Plain;
        _plain.Help(_help);
        foreach (var pane in _panes)
            foreach (var line in pane.History.Snapshot())
                _plain.Line(line.Text);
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

    // ── Nested panels ────────────────────────────────────────────

    /// <summary>Chat history — scrolls inside its own pane.</summary>
    public sealed class HistoryPanel
    {
        private const string ToolCallLabel = "🔧 Tool Call";

        private readonly Display _display;
        private readonly AgentPane _pane;

        internal HistoryPanel(Display display, AgentPane pane) => (_display, _pane) = (display, pane);

        /// <summary>The retained raw chat lines themselves, no copy (render input).</summary>
        internal IReadOnlyList<StyledLine> Lines => _pane.ChatLines;

        internal IReadOnlyList<StyledLine> Snapshot()
        {
            lock (_display._renderLock)
                return _pane.ChatLines.ToArray();
        }

        /// <summary>Append one complete line to the chat pane.</summary>
        public void AppendLine(string text, HistoryColor? color = null)
            => AppendStyled(new StyledLine(text, (color ?? HistoryColor.Default).Ansi));

        /// <summary>
        /// Appends the one dim line for a closed tool-call run. The full logical
        /// line is retained; the fold hint marks it for single-row trimming so a
        /// resize re-trims it and the count/failure tail survives.
        /// </summary>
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
                (var name, var preview) => $"{ToolCallLabel} {name}: {preview}",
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

                if (_display.IsPlain)
                    _display._plain.Line(
                        _pane.Id,
                        _pane.DisplayName,
                        styled.Text,
                        labelAgents: _display._showRoster && _display._panes.Count > 1);
                else if (_display.IsSelected(_pane))
                    _display.RepaintLocked();
            }
        }
    }

    /// <summary>The queue, hint and status state, rendered by the workspace view.</summary>
    public sealed class TranscriptPanel
    {
        private readonly Display _display;
        private readonly AgentPane _pane;

        internal TranscriptPanel(Display display, AgentPane pane) => (_display, _pane) = (display, pane);

        /// <summary>The hint last passed to <see cref="Set"/> (test seam; no rendering side effects).</summary>
        internal string? LastHint => _pane.HintText;

        /// <summary>The full status text last passed to <see cref="SetStatus"/> (test seam).</summary>
        internal string? LastStatus => _pane.StatusText;

        internal string? CurrentDelta => _pane.CurrentDelta;
        internal string? HintText => _pane.HintText;
        internal string? HintAnsi => _pane.HintColor?.Ansi;
        internal string? StatusText => _pane.StatusText;
        internal string? StatusAnsi => _pane.StatusColor?.Ansi;

        internal IReadOnlyList<StyledLine> QueueSnapshot() => _pane.QueueSnapshot;

        /// <param name="hint">
        /// Fallback line drawn in the queue panel when there is no queued text
        /// or live delta — the "start talking" cue sits exactly where the next
        /// transcribed sentence will appear.
        /// </param>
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

                // The pending marker and the live partial are interactive-only:
                // the plain path stores them but never prints them.
                if (!_display.IsPlain && _display.IsSelected(_pane))
                    _display.RepaintLocked();
            }
        }

        /// <summary>
        /// Updates the pinned status row: the full interactive text for state
        /// assertions and the plain-safe text (no meter) for redirected output.
        /// </summary>
        public void SetStatus(string text, string plainText, HistoryColor color)
        {
            lock (_display._renderLock)
            {
                _pane.StatusText = text;
                _pane.StatusColor = color;

                if (_display.IsPlain)
                    _display._plain.Status(
                        _pane.Id,
                        _pane.DisplayName,
                        plainText,
                        labelAgents: _display._showRoster && _display._panes.Count > 1);
                else if (_display.IsSelected(_pane))
                    _display.RepaintLocked();
            }
        }

        public void Clear() => Set([], null);

        /// <summary>
        /// Builds the coloured queue rows used by the view: queued lines, the
        /// live delta, else the hint. Forwards to the one composer in
        /// <see cref="WorkspaceView"/> so there is no second queue renderer.
        /// </summary>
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
            IReadOnlyList<StyledLine> previous, IReadOnlyList<StyledLine> current)
        {
            // The queue appends at the end and sends from the front, so the
            // retained block is the longest run that ends the previous list and
            // starts the current one. Counting both sides explicitly keeps a
            // rotation (one sent, one added) from netting to zero.
            var max = Math.Min(previous.Count, current.Count);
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

            return (current.Count - retained, previous.Count - retained);
        }
    }

    /// <summary>
    /// The one draft owner: a single <see cref="Input.DraftText"/> plus whether
    /// commits can be delivered. Every mutation takes the display's render lock
    /// and repaints the selected pane, so a transcription, meter or resize frame
    /// sees a stable snapshot and the draft survives every repaint.
    /// </summary>
    public sealed class InputPanel
    {
        private readonly Display _display;
        private readonly AgentPane _pane;

        internal InputPanel(Display display, AgentPane pane) => (_display, _pane) = (display, pane);

        /// <summary>The raw draft text (test seam).</summary>
        internal string Draft
        {
            get
            {
                lock (_display._renderLock)
                    return _pane.Draft.Text;
            }
        }

        /// <summary>True when a commit can be delivered (test seam).</summary>
        internal bool Available
        {
            get
            {
                lock (_display._renderLock)
                    return _pane.Available;
            }
        }

        /// <summary>The trimmed text to deliver, or <c>null</c> when blank (test seam).</summary>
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

    /// <summary>Production writer that resolves <see cref="System.Console.Out"/> per write.</summary>
    private sealed class ResolvingTextWriter(Func<TextWriter> resolve) : TextWriter
    {
        public override Encoding Encoding => resolve().Encoding;
        public override void Write(char value) => resolve().Write(value);
        public override void Write(string? value) => resolve().Write(value);
        public override void WriteLine(string? value) => resolve().WriteLine(value);
        public override void Flush() => resolve().Flush();
    }
}
