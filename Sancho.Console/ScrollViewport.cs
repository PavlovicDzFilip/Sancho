namespace Sancho.Console;

/// <summary>Which way a scroll moves relative to the newest content.</summary>
public enum ScrollDirection
{
    /// <summary>Toward earlier rows.</summary>
    Older,

    /// <summary>Toward the newest row.</summary>
    Newer,
}

/// <summary>
/// One scrollable pane's view onto a row list: the offset from the bottom, the
/// follow-at-bottom rule, line/page movement and clamping. It owns no content
/// and no terminal mechanism, so both the chat and the queue share it.
/// </summary>
internal sealed class ScrollViewport
{
    private int _scrollFromBottom;
    private int _lastTotalRows;
    private int _lastViewportHeight;

    /// <summary>
    /// True while the newest row is visible. Derived from the offset so the two
    /// cannot disagree.
    /// </summary>
    internal bool Following => _scrollFromBottom == 0;

    /// <summary>The offset from the newest row (0 = following).</summary>
    internal int ScrollFromBottom => _scrollFromBottom;

    /// <summary>
    /// True when the window the next <see cref="Resolve{T}"/> will show does not
    /// begin at the first row, so older rows lie off-screen above. Mirrors the
    /// last <see cref="Sync"/>; read it after that call, with the height you pass
    /// to <see cref="Resolve{T}"/> (Resolve itself does not mutate the offset).
    /// </summary>
    internal bool HasOlderHidden
        => TopFor(_lastTotalRows, _lastViewportHeight) > 0;

    /// <summary>
    /// True when the window the next <see cref="Resolve{T}"/> will show does not
    /// end at the newest row, so newer rows lie off-screen below. Mirrors the
    /// last <see cref="Sync"/>; read it after that call, with the height you pass
    /// to <see cref="Resolve{T}"/> (Resolve itself does not mutate the offset).
    /// </summary>
    internal bool HasNewerHidden
        => TopFor(_lastTotalRows, _lastViewportHeight) + _lastViewportHeight < _lastTotalRows; // window ends before the newest row

    /// <summary>
    /// Reconciles the offset with a new content size before a window resolve.
    /// <paramref name="appended"/> and <paramref name="trimmed"/> are the rows
    /// added at the end and dropped from the front since the previous resolve;
    /// they are explicit so a full bounded chat (append plus trim nets zero) is
    /// still anchored correctly.
    /// </summary>
    internal void Sync(int totalRows, int viewportHeight, int appended, int trimmed)
    {
        if (_scrollFromBottom == 0 || totalRows <= viewportHeight)
        {
            _scrollFromBottom = 0;
        }
        else
        {
            // Keep the same rows on screen when new output lands below the
            // view: move the anchor down by exactly the appended count. A
            // front trim needs no adjustment — the same offset now points at
            // the same retained content — and the clamp handles a dropped
            // anchor.
            _scrollFromBottom += Math.Max(0, appended);
            _scrollFromBottom = Math.Min(_scrollFromBottom, MaxOffset(totalRows, viewportHeight));
        }

        _lastTotalRows = totalRows;
        _lastViewportHeight = viewportHeight;
    }

    /// <summary>
    /// Resolves the visible window: <paramref name="height"/> rows ending at
    /// the oldest offset, top-padded with blanks when the content is shorter
    /// than the viewport so the newest row stays at the bottom.
    /// </summary>
    internal IReadOnlyList<T> Resolve<T>(IReadOnlyList<T> rows, int height, Func<T> blank)
    {
        var visible = new List<T>(height);
        if (height <= 0)
            return visible;

        var top = TopFor(rows.Count, height);
        var count = Math.Min(height, Math.Max(0, rows.Count - top));
        for (var i = 0; i < height - count; i++)
            visible.Add(blank());
        for (var i = 0; i < count; i++)
            visible.Add(rows[top + i]);
        return visible;
    }

    /// <summary>Moves one row toward older or newer content.</summary>
    internal void ScrollLine(ScrollDirection direction) => ScrollBy(Steps(direction));

    /// <summary>Moves one viewport (minus the overlap row) toward older or newer content.</summary>
    internal void ScrollPage(ScrollDirection direction)
        => ScrollBy(Steps(direction) * Math.Max(1, _lastViewportHeight - 1));

    /// <summary>Keeps a selected row inside the last measured viewport.</summary>
    internal void Reveal(int row)
    {
        if (_lastViewportHeight <= 0)
            return;
        var top = TopFor(_lastTotalRows, _lastViewportHeight);
        var bottom = top + _lastViewportHeight - 1;
        if (row < top)
            _scrollFromBottom = Math.Max(0, _lastTotalRows - row - _lastViewportHeight);
        else if (row > bottom)
            _scrollFromBottom = Math.Max(0, _lastTotalRows - row - 1);
        _scrollFromBottom = Math.Min(_scrollFromBottom, MaxOffset(_lastTotalRows, _lastViewportHeight));
    }

    // CS8524 only guards unnamed enum values, which no producer creates; every
    // named case stays exhaustive and CS8509 remains an error.
#pragma warning disable CS8524
    private static int Steps(ScrollDirection direction) => direction switch
    {
        ScrollDirection.Older => 1,
        ScrollDirection.Newer => -1,
    };
#pragma warning restore CS8524

    private void ScrollBy(int rows)
    {
        _scrollFromBottom = Math.Clamp(
            _scrollFromBottom + rows, 0, MaxOffset(_lastTotalRows, _lastViewportHeight));
    }

    private static int MaxOffset(int totalRows, int viewportHeight)
        => Math.Max(0, totalRows - viewportHeight);

    /// <summary>The first row the resolved window shows; shared by <see cref="Resolve{T}"/> and the hidden-row facts.</summary>
    private int TopFor(int totalRows, int height)
        => Math.Max(0, totalRows - height - _scrollFromBottom);
}
