namespace Sancho.Console;

public enum ScrollDirection
{
    Older,


    Newer
}

internal sealed class ScrollViewport
{
    private int _scrollFromBottom;
    private int _lastTotalRows;
    private int _lastViewportHeight;


    internal bool Following => _scrollFromBottom == 0;


    internal int ScrollFromBottom => _scrollFromBottom;


    internal bool HasOlderHidden
        => TopFor(_lastTotalRows, _lastViewportHeight) > 0;


    internal bool HasNewerHidden
        => TopFor(_lastTotalRows, _lastViewportHeight) + _lastViewportHeight < _lastTotalRows;


    internal void Sync(int totalRows, int viewportHeight, int appended, int trimmed)
    {
        if (_scrollFromBottom == 0 || totalRows <= viewportHeight)
        {
            _scrollFromBottom = 0;
        }
        else
        {
            _scrollFromBottom += Math.Max(0, appended);
            _scrollFromBottom = Math.Min(_scrollFromBottom, MaxOffset(totalRows, viewportHeight));
        }

        _lastTotalRows = totalRows;
        _lastViewportHeight = viewportHeight;
    }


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


    internal void ScrollLine(ScrollDirection direction) => ScrollBy(Steps(direction));


    internal void ScrollPage(ScrollDirection direction)
        => ScrollBy(Steps(direction) * Math.Max(1, _lastViewportHeight - 1));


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


#pragma warning disable CS8524
    private static int Steps(ScrollDirection direction) => direction switch
    {
        ScrollDirection.Older => 1,
        ScrollDirection.Newer => -1
    };
#pragma warning restore CS8524

    private void ScrollBy(int rows)
    {
        _scrollFromBottom = Math.Clamp(
            _scrollFromBottom + rows, 0, MaxOffset(_lastTotalRows, _lastViewportHeight));
    }

    private static int MaxOffset(int totalRows, int viewportHeight)
        => Math.Max(0, totalRows - viewportHeight);


    private int TopFor(int totalRows, int height)
        => Math.Max(0, totalRows - height - _scrollFromBottom);
}