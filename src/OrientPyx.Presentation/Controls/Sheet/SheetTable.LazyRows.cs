using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;

namespace OrientPyx.Presentation.Controls;

// ── Lazy rows
// A body row is built as a frame — its SheetCells with the background, tints, gridline and selection, but no content —
// and filled with the cells' controls by FillRow. A row that comes while the body scrolls (or one in the buffer outside
// the viewport) is filled later, when the dispatcher is idle, rows on screen first: a scroll step then costs only the
// frames (about a quarter of a whole row), so the table moves at once and the text follows a moment later. The body's
// panel keeps a small buffer of rows above and below the viewport (CacheLength in Styles/SheetTable.axaml); its frames
// are filled while idle, so a slow scroll meets ready rows. A frame is as tall as the filled rows, so filling never moves
// the rows under it. Code that needs a cell's control reads SheetCell.Content, which fills the row first; code that must
// not build it (a lock pushed onto every realized cell) reads SheetCell.Child. Only attached rows wait in the queue — a
// row that leaves the tree leaves it too (the cell-leak rule).
public sealed partial class SheetTable
{
    // A row is deferred when it comes within this long of the last change of the vertical offset.
    private const long ScrollingWindowMs = 300;
    // One idle pass fills rows for about this long, then gives the input and the rendering their turn.
    private const double FillSliceMs = 8;

    private long _lastVerticalScroll = long.MinValue / 2;
    private double _lastOffsetY = double.NaN;
    private double _filledRowHeight;
    private readonly List<SheetRow> _pendingRows = new();
    private bool _fillPosted;

    /// <summary>The height of a filled row since the columns were built — a frame's height.</summary>
    internal double FrameHeight => _filledRowHeight;

    private bool IsScrolling => Environment.TickCount64 - _lastVerticalScroll < ScrollingWindowMs;

    private void NoteVerticalOffset(double y)
    {
        if (!double.IsNaN(_lastOffsetY) && Math.Abs(y - _lastOffsetY) > 0.01)
            _lastVerticalScroll = Environment.TickCount64;
        _lastOffsetY = y;
    }

    // New columns: new rows, of another height perhaps; the old ones leave the tree (and the queue) on their own.
    private void ResetLazyRows()
    {
        _filledRowHeight = 0;
        _pendingRows.Clear();
    }

    internal void NoteFilledRowHeight(double height)
    {
        if (height > _filledRowHeight)
            _filledRowHeight = height;
    }

    // A frame landed in the tree: filled at once — as every row was before — unless the body is scrolling or the row lies
    // in the buffer, off the screen; then when idle. While no row has been filled since the columns were built the height
    // of a frame is unknown, so the row is filled at once even then: frames built too low right after a rebuild grew when
    // filled and pushed the row just scrolled to (a new one at the bottom) off the screen, its focus with it.
    internal void OnRowRealized(SheetRow row)
    {
        if (_filledRowHeight <= 0 || (!IsScrolling && OnScreen(row)))
        {
            row.EnsureFilled();
            return;
        }
        if (!_pendingRows.Contains(row))
            _pendingRows.Add(row);
        PostFill();
    }

    internal void OnRowGone(SheetRow row) => _pendingRows.Remove(row);

    internal void FillRow(SheetRow row)
    {
        foreach (var child in row.Children)
        {
            if (child is not SheetCell { Child: null } cell)
                continue;
            var content = _cellFactory!.Build(cell.Column);
            // Plain controls inside the cell (a checkbox, the delete button) can't reach the lock on their own; bind
            // them here, where the table is known and every row passes through.
            SheetLock.ApplyTo(content, this);
            cell.Content = content;
        }
    }

    private void PostFill()
    {
        if (_fillPosted)
            return;
        _fillPosted = true;
        Dispatcher.UIThread.Post(FillPendingRows, DispatcherPriority.Background);
    }

    private void FillPendingRows()
    {
        _fillPosted = false;
        if (_pendingRows.Count == 0)
            return;
        // The rows on screen first, then the buffer.
        var onScreen = _pendingRows.Where(OnScreen).ToList();
        var order = onScreen.Concat(_pendingRows.Except(onScreen)).ToList();
        var clock = Stopwatch.StartNew();
        foreach (var row in order)
        {
            _pendingRows.Remove(row);
            row.EnsureFilled();
            if (clock.Elapsed.TotalMilliseconds >= FillSliceMs)
                break;
        }
        if (_pendingRows.Count > 0)
            PostFill();
    }

    // Whether the row's item lies in the body's viewport, by its index and the filled rows' height (all rows are one
    // height). Unknown yet (no row filled, no layout) counts as on screen: the first rows are filled at once.
    private bool OnScreen(SheetRow row)
    {
        if (_body is null || _bodyScroll is not { } scroll || scroll.Viewport.Height <= 0 || _filledRowHeight <= 0)
            return true;
        if (row.FindAncestorOfType<ListBoxItem>() is not { } item)
            return true;
        var index = _body.IndexFromContainer(item);
        if (index < 0)
            return true;
        var height = _filledRowHeight + item.Padding.Top + item.Padding.Bottom
                     + item.BorderThickness.Top + item.BorderThickness.Bottom;
        var top = index * height;
        var offset = scroll.Offset.Y;
        return top < offset + scroll.Viewport.Height && top + height > offset;
    }
}

/// <summary>
/// A body row of a <see cref="SheetTable"/>: the cells of one item, built as a frame and filled by the table — at once,
/// or when idle for a row that came while the body scrolled (see SheetTable.LazyRows.cs).
/// </summary>
internal sealed class SheetRow(SheetTable table) : Grid
{
    public bool IsFilled { get; private set; }

    public void EnsureFilled()
    {
        if (IsFilled)
            return;
        IsFilled = true;
        table.FillRow(this);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        if (!IsFilled)
            table.OnRowRealized(this);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        table.OnRowGone(this);
        base.OnDetachedFromVisualTree(e);
    }

    // A frame is as tall as a filled row, so the rows below don't move (nor the scroll jump) when it is filled.
    protected override Size MeasureOverride(Size availableSize)
    {
        var size = base.MeasureOverride(availableSize);
        if (IsFilled)
            table.NoteFilledRowHeight(size.Height);
        else
            size = size.WithHeight(Math.Max(size.Height, table.FrameHeight));
        return size;
    }
}
