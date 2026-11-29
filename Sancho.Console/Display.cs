namespace Sancho.Console;

/// <summary>
/// The orchestrator-facing display facade. It owns the workspace state and the
/// terminal lifecycle, and delegates all geometry and composition to the pure
/// <see cref="Layout"/> / <see cref="WorkspaceFrame"/> module. Two output modes:
/// the full-screen alternate-buffer workspace, and a plain line stream when
/// stdout is redirected or the terminal cannot draw the frame.
/// </summary>
public sealed class Display : IDisposable
{
    /// <summary>How many chat lines the interactive pane keeps in memory.</summary>
    internal const int ChatCapacity = 500;

    private readonly object _renderLock = new();
    private readonly TextWriter? _output;
    private readonly Func<(int Width, int Height)> _size;
    private readonly PlainOutput _plain;
    private readonly Focus _focus = new();

    private readonly List<FrameCell> _chat = [];
    private IReadOnlyList<FrameCell> _queue = [];
    private string? _delta;
    private FrameCell? _hint;
    private FrameCell _meters = new("", null);
    private FrameCell _status = new("", null);
    private IReadOnlyList<LegendEntry> _legend = [];

    private string?[] _lastFrame = [];
    private int _lastWidth;
    private int _lastHeight;

    private bool _plainMode;
    private bool _alternateEntered;
    private bool _restored;
    private bool _completed;

    /// <summary>Production display: writes to <see cref="System.Console"/> at write time.</summary>
    public Display()
        : this(
            output: null,
            size: () => (System.Console.WindowWidth, System.Console.WindowHeight),
            interactive: !System.Console.IsOutputRedirected)
    {
    }

    /// <summary>Test seam: an explicit writer, terminal size and mode.</summary>
    internal Display(TextWriter? output, Func<(int Width, int Height)> size, bool interactive)
    {
        _output = output;
        _size = size;
        _plainMode = !interactive;
        _plain = new PlainOutput(() => Output);

        History = new HistoryPanel(this);
        Transcript = new TranscriptPanel(this);
        Input = new InputPanel(this);
    }

    public HistoryPanel History { get; }
    public TranscriptPanel Transcript { get; }
    public InputPanel Input { get; }

    /// <summary>True when this instance renders the plain line stream.</summary>
    internal bool IsPlain => _plainMode;

    /// <summary>The focused pane (flow/test seam; the frame renders it from state).</summary>
    internal FocusPane CurrentFocus => _focus.Current;

    /// <summary>The number of chat lines held in memory (test seam).</summary>
    internal int ChatLineCount
    {
        get { lock (_renderLock) return _chat.Count; }
    }

    /// <summary>The current per-frame state (test seam for frame assertions).</summary>
    internal WorkspaceState CurrentState
    {
        get { lock (_renderLock) return BuildState(); }
    }

    /// <summary>True when stdout is redirected (kept for the direct-call test seam).</summary>
    internal static bool IsOutputRedirected => System.Console.IsOutputRedirected;

    /// <summary>Holds the sidebar legend and paints the first frame (or prints the legend once).</summary>
    public void Start(IReadOnlyList<LegendEntry> legend)
    {
        lock (_renderLock)
        {
            _legend = legend;
            if (_plainMode)
            {
                _plain.PrintLegend(legend.Select(entry => entry.Text).ToArray());
                return;
            }

            try
            {
                _alternateEntered = true;
                Write("\e[?1049h"); // enter the alternate buffer
                Write("\e[2J");     // start from a blank screen
                Write("\e[?25l");   // hide the cursor while the frame is live
                Repaint();
            }
            catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
            {
                DegradeToPlain();
            }
        }
    }

    /// <summary>Restores the terminal and writes the final plain farewell exactly once.</summary>
    public void Complete()
    {
        lock (_renderLock)
        {
            if (_completed)
                return;
            _completed = true;
            Restore();
            _plain.Append("✅ Done.");
        }
    }

    /// <summary>Restores the terminal only (Dispose backstop); idempotent.</summary>
    public void Stop()
    {
        lock (_renderLock)
        {
            Restore();
        }
    }

    public void Dispose() => Stop();

    /// <summary>Cycles Sidebar → Chat → Input and repaints the focus cue.</summary>
    public void CycleFocus()
    {
        lock (_renderLock)
        {
            _focus.Cycle();
            if (!_plainMode)
                Repaint();
        }
    }

    /// <summary>Composes the frame for the current size and state (test seam).</summary>
    internal IReadOnlyList<string> ComposeCurrentFrame()
    {
        lock (_renderLock)
        {
            var (width, height) = _size();
            return ComposeRows(width, height);
        }
    }

    private IReadOnlyList<string> ComposeRows(int width, int height) =>
        WorkspaceFrame.Compose(BuildState(), Layout.Compute(width, height, _legend.Count));

    private TextWriter Output => _output ?? System.Console.Out;

    private void Write(string text) => Output.Write(text);

    private void Restore()
    {
        if (_restored)
            return;
        _restored = true;
        // Restore even after degrading to plain: the alternate buffer may have
        // been entered before the first frame write failed.
        if (!_alternateEntered)
            return;

        try
        {
            Write("\e[?25h");   // show the cursor
            Write("\e[?1049l"); // leave the alternate buffer
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
        {
        }
    }

    private void Repaint()
    {
        if (_plainMode)
            return;

        try
        {
            var (width, height) = _size();
            if (width <= 0 || height <= 0)
                return;

            var rows = ComposeRows(width, height);

            // A size change invalidates every row; clear and repaint from scratch.
            if (width != _lastWidth || height != _lastHeight)
            {
                _lastWidth = width;
                _lastHeight = height;
                _lastFrame = new string?[rows.Count];
                Write("\e[2J");
            }
            else if (_lastFrame.Length != rows.Count)
            {
                _lastFrame = new string?[rows.Count];
            }

            // Incremental write: only rows that changed since the last frame.
            for (var i = 0; i < rows.Count && i < _lastFrame.Length; i++)
            {
                if (_lastFrame[i] == rows[i])
                    continue;
                Write($"\e[{i + 1};1H{rows[i]}\e[K");
                _lastFrame[i] = rows[i];
            }
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException or InvalidOperationException)
        {
            // A terminal that cannot draw the frame (or died mid-write) must not
            // crash the run: restore what we can and stream plainly from here.
            DegradeToPlain();
        }
    }

    private void DegradeToPlain()
    {
        _plainMode = true;
        try
        {
            if (_status.Text.Length > 0)
                _plain.PrintStatus(_status.Text);
        }
        catch (Exception ex) when (ex is IOException or PlatformNotSupportedException)
        {
        }
    }

    private void AppendHistory(string text, HistoryColor color)
    {
        if (_plainMode)
        {
            _plain.Append(text);
            return;
        }

        _chat.Add(new FrameCell(text, color.Ansi));
        if (_chat.Count > ChatCapacity)
            _chat.RemoveRange(0, _chat.Count - ChatCapacity);
        Repaint();
    }

    private WorkspaceState BuildState() => new()
    {
        // A snapshot: the frame is an immutable per-frame copy. Read under
        // _renderLock, so the copy cannot race a concurrent append.
        Chat = _chat.ToArray(),
        Queue = _queue,
        Delta = _delta,
        Hint = _hint,
        Meters = _meters,
        Status = _status,
        Draft = Input.Draft,
        Placeholder = Input.Placeholder,
        InputAvailable = Input.IsAvailable,
        Focus = _focus.Current,
        Legend = _legend,
    };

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

    // ── ANSI helpers ──────────────────────────────────────────────

    internal static string FormatLine(string text, HistoryColor color)
        => $"{color.Ansi}{text}{HistoryColor.Default.Ansi}";

    // ── Nested panels ────────────────────────────────────────────

    /// <summary>Main pane — the chat history, or the plain line stream.</summary>
    public sealed class HistoryPanel
    {
        private readonly Display _display;

        internal HistoryPanel(Display display) => _display = display;

        /// <summary>Appends one line to the chat pane or the plain stream.</summary>
        public void AppendLine(string text, HistoryColor? color = null)
        {
            color ??= HistoryColor.Default;
            lock (_display._renderLock)
            {
                _display.AppendHistory(text, color);
            }
        }
    }

    /// <summary>Queue strip, meters, status and the compatibility surface.</summary>
    public sealed class TranscriptPanel
    {
        private readonly Display _display;
        private string? _lastHint;
        private string? _statusText;
        private string? _metersText;

        internal TranscriptPanel(Display display) => _display = display;

        /// <summary>The hint last recorded (test seam; no rendering side effects).</summary>
        internal string? LastHint => _lastHint;

        /// <summary>The state word last passed to <see cref="SetStatus"/> (test seam).</summary>
        internal string? LastStatus => _statusText;

        /// <summary>The meters last passed to <see cref="SetMeters"/> (test seam).</summary>
        internal string? LastMeters => _metersText;

        /// <summary>
        /// Sets the queued snapshot and live delta. Interactive mode paints them
        /// into the queue strip; the plain compatibility path prints queued
        /// lines only (never the live <c>▶</c> delta) for direct callers.
        /// </summary>
        public void Set(
            IReadOnlyList<TranscriptLine> queued,
            string? currentDelta,
            string? hint = null,
            HistoryColor? hintColor = null)
        {
            _lastHint = hint;
            lock (_display._renderLock)
            {
                if (_display._plainMode)
                {
                    foreach (var q in queued)
                        _display._plain.Append(WorkspaceFrame.QueuePrefix + q.Text);
                    return;
                }

                _display._queue = queued.Select(ToCell).ToArray();
                _display._delta = currentDelta;
                _display._hint = hint is null ? null : ToHint(hint, hintColor);
                _display.Repaint();
            }
        }

        /// <summary>Records the idle/activity cue; the next <see cref="Set"/> paints it.</summary>
        internal void SetHint(string? text, HistoryColor color)
        {
            _lastHint = text;
            lock (_display._renderLock)
            {
                _display._hint = text is null ? null : new FrameCell(text, color.Ansi);
            }
        }

        /// <summary>Sets the meters row; never printed on the plain path.</summary>
        internal void SetMeters(string text)
        {
            lock (_display._renderLock)
            {
                _metersText = text;
                _display._meters = new FrameCell(text, null);
                // Repaint here too, so a lone meter update cannot leave a stale
                // frame; the row diff makes the paired status repaint cheap.
                _display.Repaint();
            }
        }

        /// <summary>Sets the status word; the plain path prints only on text change.</summary>
        public void SetStatus(string text, HistoryColor color)
        {
            lock (_display._renderLock)
            {
                _statusText = text;
                _display._status = new FrameCell(text, color.Ansi);
                if (_display._plainMode)
                    _display._plain.PrintStatus(text);
                else
                    _display.Repaint();
            }
        }

        public void Clear() => Set([], null);

        /// <summary>
        /// Builds the queue-strip rows exactly as the interactive frame does.
        /// Pure seam — no console access; maps <see cref="TranscriptLine"/> to
        /// the neutral <see cref="FrameCell"/> so the frame never names Display.
        /// </summary>
        internal static IReadOnlyList<string> ComposeContent(
            IReadOnlyList<TranscriptLine> queued,
            string? currentDelta,
            string? hint,
            HistoryColor? hintColor,
            int width)
        {
            var cells = queued.Select(ToCell).ToArray();
            var hintCell = hint is null ? (FrameCell?)null : ToHint(hint, hintColor);
            return WorkspaceFrame.ComposeQueueRows(cells, currentDelta, hintCell, width);
        }

        private static FrameCell ToCell(TranscriptLine line) => new(line.Text, line.Color?.Ansi);

        private static FrameCell ToHint(string hint, HistoryColor? hintColor) =>
            new(hint, (hintColor ?? HistoryColor.Dim).Ansi);
    }

    /// <summary>
    /// The single source of the input row's draft and its availability. Every
    /// edit takes the render lock, and the frame reads a snapshot of the same
    /// buffer, so a redraw and a keystroke cannot disagree.
    /// </summary>
    public sealed class InputPanel
    {
        internal const string PlaceholderText = WorkspaceFrame.DefaultPlaceholder;

        private readonly Display _display;
        private readonly DraftBuffer _buffer = new();
        private bool _available = true;

        internal InputPanel(Display display) => _display = display;

        /// <summary>The draft text (a view over the one buffer).</summary>
        public string Draft => _buffer.Text;

        public string Placeholder => PlaceholderText;

        /// <summary>
        /// True while a commit can be delivered. Starts <c>true</c> so a test
        /// that drives keys without <c>RunAsync</c> can type; <c>RunAsync</c>
        /// then sets it from stdin availability, and the agent consumer clears
        /// it when the assistant stops.
        /// </summary>
        internal bool IsAvailable => _available;

        /// <summary>The trimmed text a commit would deliver, or null when empty.</summary>
        internal string? PendingText => _buffer.PendingText();

        public void SetDraft(string? text)
        {
            lock (_display._renderLock)
            {
                _buffer.Set(text);
                Repaint();
            }
        }

        /// <summary>Appends one printable character and repaints.</summary>
        internal void Append(char character)
        {
            lock (_display._renderLock)
            {
                _buffer.Append(character);
                Repaint();
            }
        }

        /// <summary>Removes the last character and repaints.</summary>
        internal void Backspace()
        {
            lock (_display._renderLock)
            {
                _buffer.Backspace();
                Repaint();
            }
        }

        /// <summary>Clears the draft and repaints.</summary>
        internal void ClearDraft()
        {
            lock (_display._renderLock)
            {
                _buffer.Clear();
                Repaint();
            }
        }

        /// <summary>Marks the box available or unavailable and repaints it.</summary>
        internal void SetAvailable(bool available)
        {
            lock (_display._renderLock)
            {
                _available = available;
                Repaint();
            }
        }

        private void Repaint()
        {
            if (!_display._plainMode)
                _display.Repaint();
        }
    }
}
