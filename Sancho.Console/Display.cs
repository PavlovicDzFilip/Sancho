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
/// The run's display facade: it holds workspace state and one output mode,
/// owns the alternate-screen lifecycle and the per-row diff writer, and is the
/// only display type the orchestrator and capture adapters name. Panel geometry
/// belongs to <see cref="WorkspaceView"/>.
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

    private readonly object _renderLock = new();
    private readonly TextWriter _output;
    private readonly Func<(int Width, int Height)> _size;
    private readonly Func<bool> _ansiSupported;
    private readonly PlainOutput _plain;
    private readonly ScrollViewport _chatViewport = new();
    private readonly ScrollViewport _queueViewport = new();
    private readonly ChatFoldCache _chatFold = new();
    private readonly QueueFoldCache _queueFold = new();

    private OutputMode _mode;
    private IReadOnlyList<string> _help = [];
    private bool _started;
    private bool _alternateScreen;
    private bool _cursorHidden;
    private bool _disposed;
    private int _lastWidth = -1;
    private int _lastHeight = -1;
    private string[]? _lastFrame;
    private IReadOnlyList<StyledLine>? _lastRenderedChat;
    private int _chatAppended;
    private int _chatTrimmed;
    private int _queueAppended;
    private int _queueTrimmed;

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
    {
        _output = output;
        _size = size;
        _mode = mode;
        _ansiSupported = ansiSupported ?? WorkspaceView.IsTerminalAnsiCapable;
        _plain = new PlainOutput(output);
        History = new HistoryPanel(this);
        Transcript = new TranscriptPanel(this);
        InputRow = new InputPanel(this);
    }

    public HistoryPanel History { get; }
    public TranscriptPanel Transcript { get; }

    /// <summary>
    /// The single draft and its availability. Named <c>InputRow</c> rather than
    /// <c>Input</c> so it does not shadow the <c>Sancho.Console.Input</c>
    /// namespace the facade already imports.
    /// </summary>
    public InputPanel InputRow { get; }

    /// <summary>True when the run writes the plain line stream instead of the workspace.</summary>
    internal bool IsPlain => _mode == OutputMode.Plain;

    /// <summary>The last rendered frame (test seam; empty before the first frame).</summary>
    internal IReadOnlyList<string> LastFrame => _lastFrame ?? [];

    /// <summary>The chat pane's scroll state (test seam).</summary>
    internal ScrollViewport ChatViewport => _chatViewport;

    /// <summary>The queue pane's scroll state (test seam).</summary>
    internal ScrollViewport QueueViewport => _queueViewport;

    /// <summary>Raw chat lines folded so far (test seam; zero on a scroll repaint).</summary>
    internal int ChatLinesFolded => _chatFold.LinesFolded;

    /// <summary>The chat list handed to the last render (test seam; the retained list itself).</summary>
    internal IReadOnlyList<StyledLine> LastRenderedChat => _lastRenderedChat ?? [];

    internal static string FormatLine(string text, HistoryColor color)
        => $"{color.Ansi}{text}{HistoryColor.Default.Ansi}";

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

    /// <summary>Moves the target pane's view, then repaints; mute and turn state are untouched.</summary>
    internal void Scroll(ScrollTarget target, ScrollUnit unit, ScrollDirection direction)
    {
        lock (_renderLock)
        {
            // CS8524 only guards unnamed enum values; every named case stays
            // exhaustive and CS8509 remains an error.
#pragma warning disable CS8524
            var viewport = target switch
            {
                ScrollTarget.Chat => _chatViewport,
                ScrollTarget.Queue => _queueViewport,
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

            var state = BuildStateLocked();
            var rows = WorkspaceView.Render(state, width, height, ansi: true, out var cachesRefreshed);
            if (cachesRefreshed)
            {
                _chatAppended = 0;
                _chatTrimmed = 0;
                _queueAppended = 0;
                _queueTrimmed = 0;
            }

            DiffWrite(rows);
            _lastFrame = rows.ToArray();
            _lastRenderedChat = state.Chat;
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

    private WorkspaceState BuildStateLocked()
        => new(
            History.Lines,
            Transcript.QueueSnapshot(),
            Transcript.CurrentDelta,
            Transcript.HintText,
            Transcript.HintAnsi,
            Transcript.StatusText,
            Transcript.StatusAnsi,
            _help,
            _chatViewport,
            _queueViewport,
            _chatAppended,
            _chatTrimmed,
            _queueAppended,
            _queueTrimmed,
            _chatFold,
            _queueFold,
            InputRow.Draft,
            InputRow.Available);

    private void DegradeBeforeFrames()
    {
        _mode = OutputMode.Plain;
        _plain.Help(_help);
        foreach (var line in History.Snapshot())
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
        private readonly List<StyledLine> _lines = [];

        internal HistoryPanel(Display display) => _display = display;

        /// <summary>The retained raw chat lines themselves, no copy (render input).</summary>
        internal IReadOnlyList<StyledLine> Lines => _lines;

        internal IReadOnlyList<StyledLine> Snapshot()
        {
            lock (_display._renderLock)
                return _lines.ToArray();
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
                _lines.Add(styled);
                _display._chatAppended++;
                while (_lines.Count > ChatCapacity)
                {
                    _lines.RemoveAt(0);
                    _display._chatTrimmed++;
                    _display._chatFold.NoteTrimmed();
                }

                if (_display.IsPlain)
                    _display._plain.Line(styled.Text);
                else
                    _display.RepaintLocked();
            }
        }
    }

    /// <summary>The queue, hint and status state, rendered by the workspace view.</summary>
    public sealed class TranscriptPanel
    {
        private readonly Display _display;
        private IReadOnlyList<StyledLine> _queueSnapshot = [];
        private string? _currentDelta;
        private string? _hintText;
        private HistoryColor? _hintColor;
        private string? _statusText;
        private HistoryColor? _statusColor;

        internal TranscriptPanel(Display display) => _display = display;

        /// <summary>The hint last passed to <see cref="Set"/> (test seam; no rendering side effects).</summary>
        internal string? LastHint => _hintText;

        /// <summary>The full status text last passed to <see cref="SetStatus"/> (test seam).</summary>
        internal string? LastStatus => _statusText;

        internal string? CurrentDelta => _currentDelta;
        internal string? HintText => _hintText;
        internal string? HintAnsi => _hintColor?.Ansi;
        internal string? StatusText => _statusText;
        internal string? StatusAnsi => _statusColor?.Ansi;

        internal IReadOnlyList<StyledLine> QueueSnapshot() => _queueSnapshot;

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
                _currentDelta = currentDelta;
                _hintText = hint;
                _hintColor = hintColor;

                var snapshot = queued
                    .Select(line => new StyledLine(line.Text, line.Color?.Ansi))
                    .ToArray();
                var (appended, trimmed) = CountQueueChange(_queueSnapshot, snapshot);
                _display._queueAppended += appended;
                _display._queueTrimmed += trimmed;
                _queueSnapshot = snapshot;

                // The pending marker and the live partial are interactive-only:
                // the plain path stores them but never prints them.
                if (!_display.IsPlain)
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
                _statusText = text;
                _statusColor = color;

                if (_display.IsPlain)
                    _display._plain.Status(plainText);
                else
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
    /// and repaints, so a transcription, meter or resize frame sees a stable
    /// snapshot and the draft survives every repaint.
    /// </summary>
    public sealed class InputPanel
    {
        private readonly Display _display;
        private readonly DraftText _draft = new();
        private bool _available = true;

        internal InputPanel(Display display) => _display = display;

        /// <summary>The raw draft text (test seam).</summary>
        internal string Draft
        {
            get
            {
                lock (_display._renderLock)
                    return _draft.Text;
            }
        }

        /// <summary>True when a commit can be delivered (test seam).</summary>
        internal bool Available
        {
            get
            {
                lock (_display._renderLock)
                    return _available;
            }
        }

        /// <summary>The trimmed text to deliver, or <c>null</c> when blank (test seam).</summary>
        internal string? PendingText
        {
            get
            {
                lock (_display._renderLock)
                    return _draft.PendingText;
            }
        }

        internal void Append(char character) => MutateLocked(() => _draft.Append(character));

        internal void RemoveLastCharacter() => MutateLocked(_draft.RemoveLastCharacter);

        internal void Clear() => MutateLocked(_draft.Clear);

        internal void SetAvailable(bool available) => MutateLocked(() => _available = available);

        private void MutateLocked(Action mutate)
        {
            lock (_display._renderLock)
            {
                mutate();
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
