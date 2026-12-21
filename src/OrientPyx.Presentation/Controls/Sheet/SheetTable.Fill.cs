using Avalonia;
using Avalonia.Collections;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.Services.Undo;

namespace OrientPyx.Presentation.Controls;

// ── Fill handle (Excel / Google Sheets)
// A dot at the bottom-right corner of the selection. Dragging it down / up — or right / left, one direction at a time —
// writes the selection's values into the cells it passes: a copy or a continued series (SheetFillSeries); Ctrl (⌥ on
// macOS) held during the drag switches between the two; a double click fills down to the last row of the view; Esc
// cancels. The writes go through the paste paths (PastePath / CheckPaste / a combo's label match), as one undo step, so
// a column paste can't take does not take a fill either. The dot, the dashed outline of the cells being filled and the
// value tip live on their own layer over the body (PART_FillLayer), placed from the realized corner cell after every
// layout pass; nothing on the layer refers to a row or a cell, so no row outlives its scroll (the cell-leak rule).
public sealed partial class SheetTable
{
    private const double FillHandleHitSize = 15;
    private const double FillDotSize = 9;

    private Canvas? _fillLayer;
    private Border? _fillHandle;
    private Rectangle? _fillPreview;
    private Border? _fillTip;
    private TextBlock? _fillTipValue;
    private TextBlock? _fillTipHint;
    private Rect? _fillClip;

    private bool _fillDragging;
    private CellBlock _fillSource;
    private FillTarget? _fillTarget;
    private bool _fillToggle;
    // The pointer on the fill layer, for the value tip.
    private Point _fillPointer;

    /// <summary>A block of cells: rows Top..Bottom of the view, leaf columns Left..Right (inclusive).</summary>
    private readonly record struct CellBlock(int Top, int Bottom, int Left, int Right);

    /// <summary>The cells a drag adds: rows (<see cref="Vertical"/>) or columns From..To, inclusive; Step = +1
    /// down / right, -1 up / left.</summary>
    private readonly record struct FillTarget(bool Vertical, int From, int To, int Step);

    // Builds the layer's three parts once the template is applied. Styled in Styles/SheetTable.axaml.
    private void AttachFillLayer(Canvas? layer)
    {
        _fillLayer = layer;
        _fillClip = null;
        if (layer is null)
            return;
        layer.Children.Clear();

        var dot = new Ellipse
        {
            Width = FillDotSize,
            Height = FillDotSize,
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
        dot.Classes.Add("sheetFillDot");
        _fillHandle = new Border
        {
            Width = FillHandleHitSize,
            Height = FillHandleHitSize,
            Background = Brushes.Transparent,
            Cursor = new Cursor(StandardCursorType.Cross),
            IsVisible = false,
            Child = dot,
        };
        _fillHandle.Classes.Add("sheetFillHandle");
        ToolTip.SetShowDelay(_fillHandle, 700);
        // The text is read on hover, so a language switch needs nothing else.
        _fillHandle.PointerEntered += (_, _) =>
        {
            if (_fillHandle is not null && Localization is not null)
                ToolTip.SetTip(_fillHandle, string.Format(Localization.Get("Sheet.Fill.Tooltip"), PlatformKeys.FillToggleName()));
        };

        _fillPreview = new Rectangle
        {
            IsHitTestVisible = false,
            IsVisible = false,
            StrokeThickness = 1.5,
            StrokeDashArray = new AvaloniaList<double> { 3, 2 },
        };
        _fillPreview.Classes.Add("sheetFillPreview");

        _fillTipValue = new TextBlock { FontWeight = FontWeight.SemiBold };
        _fillTipValue.Classes.Add("sheetFillTipValue");
        _fillTipHint = new TextBlock { FontSize = 11 };
        _fillTipHint.Classes.Add("sheetFillTipHint");
        var tipLines = new StackPanel { Spacing = 1 };
        tipLines.Children.Add(_fillTipValue);
        tipLines.Children.Add(_fillTipHint);
        _fillTip = new Border { IsHitTestVisible = false, IsVisible = false, Child = tipLines };
        _fillTip.Classes.Add("sheetFillTip");

        layer.Children.Add(_fillPreview);
        layer.Children.Add(_fillHandle);
        layer.Children.Add(_fillTip);
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        // Scrolling, a column resize, rows realized: every one ends in a layout pass, which moves the dot.
        // Subscribed only while attached — the layout manager would otherwise keep a closed page's table alive.
        LayoutUpdated += OnFillLayoutUpdated;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        LayoutUpdated -= OnFillLayoutUpdated;
        CancelFillDrag();
        base.OnDetachedFromVisualTree(e);
    }

    private void OnFillLayoutUpdated(object? sender, EventArgs e) => UpdateFillOverlay();

    private bool IsInFillLayer(Visual? source) =>
        source is not null && _fillLayer is not null && (source == _fillLayer || _fillLayer.IsVisualAncestorOf(source));

    // ── What can be filled

    // A column takes a fill where it takes a paste: a text / flag path, or an option list matched by label.
    private static bool IsFillable(SheetColumn column) =>
        column.Kind != SheetCellKind.Actions && (column.PastePath is not null || column.IsComboPaste);

    // A free-text column: the only kind a series is written to (an option list, a flag or a choice field gets copies).
    private static bool TakesSeries(SheetColumn column) =>
        column.PastePath is not null && !column.CheckPaste && !column.IsComboPaste && !column.PasteWritesValue;

    // What a source pattern writes into a column: the series, a copy, or — in a column of unique values (a number, a
    // chip), where a copy would only collide — the series whatever the toggle, a blank to clear, else nothing (null).
    private static bool? FillMode(SheetFillSeries pattern, SheetColumn column, IReadOnlyList<string> source, bool toggle)
    {
        if (!column.UniqueValues)
            return pattern.UsesSeries(toggle) && TakesSeries(column);
        if (pattern.HasSeries && TakesSeries(column))
            return true;
        return source.All(string.IsNullOrWhiteSpace) ? false : null;
    }

    // The toggle hint applies only where the toggle changes something.
    private static bool ToggleMatters(SheetFillSeries pattern, SheetColumn column) =>
        !column.UniqueValues && pattern.HasSeries && TakesSeries(column);

    // The value a source cell gives a fill: what its editor holds (the row's PastePath) for a text column, else what
    // a copy reads (a combo's label, a flag as TRUE / FALSE).
    private static string FillSourceText(SheetColumn column, object? row)
    {
        if (row is null)
            return string.Empty;
        if (column.PastePath is { } path && !column.CheckPaste && !column.IsComboPaste && ReadPath(row, path) is string text)
            return text;
        return CopyText(column, row);
    }

    // A cell its row lets be edited (SheetColumn.EnabledPath): a fill or a paste writes nothing into one it greys out — on
    // the roster a closed day or a day the participant doesn't run.
    private static bool IsCellEnabled(SheetColumn column, object row) =>
        column.EnabledPath is not { } enabled || ReadPath(row, enabled) is not false;

    // A cell holding several values at once (SheetColumn.MixedPath — a merged roster cell's «різні»): nothing to fill from.
    private static bool IsMixed(SheetColumn column, object? row) =>
        row is not null && column.MixedPath is { } mixed && ReadPath(row, mixed) is true;

    // A column's source cells include a «різні»: the column writes nothing.
    private bool AnyMixed(CellBlock source, SheetColumn column)
    {
        if (column.MixedPath is null)
            return false;
        for (var r = source.Top; r <= source.Bottom && r < _sortedItems.Count; r++)
            if (IsMixed(column, _sortedItems[r]))
                return true;
        return false;
    }

    // A row's source cells (a sideways fill) include a «різні»: the row writes nothing.
    private static bool RowMixed(CellBlock source, object? row, List<SheetColumn> columns)
    {
        for (var c = source.Left; c <= source.Right && c < columns.Count; c++)
            if (IsFillable(columns[c]) && IsMixed(columns[c], row))
                return true;
        return false;
    }

    private List<SheetColumn> LeafColumns()
    {
        var columns = new List<SheetColumn>();
        foreach (var band in _visibleBands)
            columns.AddRange(band.Columns);
        return columns;
    }

    // The selection as a block, when the dot belongs on it: an open table, no live editor, and at least one column of
    // the selection taking a fill.
    private CellBlock? FillableSelection()
    {
        if (IsLocked || IsEditing || !IsEffectivelyVisible || _anchorRow < 0 || _anchorRow >= _sortedItems.Count || _focusedColumn < 0)
            return null;
        var row = _activeRow >= 0 ? _activeRow : _anchorRow;
        var col = _activeCol >= 0 ? _activeCol : _focusedColumn;
        var block = new CellBlock(Math.Min(_anchorRow, row), Math.Max(_anchorRow, row),
            Math.Min(_focusedColumn, col), Math.Max(_focusedColumn, col));
        if (block.Bottom >= _sortedItems.Count)
            return null;
        var columns = LeafColumns();
        for (var c = block.Left; c <= block.Right && c < columns.Count; c++)
            if (IsFillable(columns[c]))
                return block;
        return null;
    }

    // ── Geometry (all on the fill layer)

    private Rect? LayerBounds(Visual visual) =>
        _fillLayer is not null && visual.TranslatePoint(default, _fillLayer) is { } at ? new Rect(at, visual.Bounds.Size) : null;

    // The body's viewport on the layer.
    private Rect? FillViewport() =>
        _bodyScroll is not null && _fillLayer is not null && _bodyScroll.TranslatePoint(default, _fillLayer) is { } at
            ? new Rect(at, _bodyScroll.Viewport)
            : null;

    // The rows on screen (realized and shown — a focused row kept past the viewport is hidden), with their view index.
    private IEnumerable<(int Index, Control Container)> ShownRows()
    {
        if (_body is null)
            yield break;
        foreach (var container in _body.GetRealizedContainers())
            if (container.IsVisible && _body.IndexFromContainer(container) is var index && index >= 0)
                yield return (index, container);
    }

    // The cells of a row container, in the order BuildRow laid them out.
    private static IEnumerable<SheetCell> RowCells(Control container)
    {
        foreach (var d in container.GetVisualDescendants())
        {
            if (d is not SheetCell first)
                continue;
            if (first.GetVisualParent() is Panel row)
                foreach (var child in row.Children)
                    if (child is SheetCell cell)
                        yield return cell;
            yield break;
        }
    }

    private static SheetCell? CellIn(Control container, int column)
    {
        foreach (var cell in RowCells(container))
            if (cell.ColumnIndex == column)
                return cell;
        return null;
    }

    // A block's rectangle on the layer. A block edge on a row that is not on screen lies just past the viewport's edge on
    // that side (the layer's clip hides it), so a block reaching off screen is drawn open on that side.
    private Rect? BlockRect(CellBlock block)
    {
        if (FillViewport() is not { } viewport)
            return null;
        double? top = null, bottom = null, left = null, right = null;
        var first = int.MaxValue;
        var any = false;
        foreach (var (index, container) in ShownRows())
        {
            any = true;
            first = Math.Min(first, index);
            if (LayerBounds(container) is not { } rect)
                continue;
            if (index == block.Top)
                top = rect.Top;
            if (index == block.Bottom)
                bottom = rect.Bottom;
            if (left is null && CellIn(container, block.Left) is { } l && LayerBounds(l) is { } lr)
                left = lr.Left;
            if (right is null && CellIn(container, block.Right) is { } r && LayerBounds(r) is { } rr)
                right = rr.Right;
        }
        if (!any || left is null || right is null)
            return null;
        top ??= block.Top < first ? viewport.Top - 4 : viewport.Bottom + 4;
        bottom ??= block.Bottom < first ? viewport.Top - 4 : viewport.Bottom + 4;
        return new Rect(new Point(left.Value, top.Value), new Point(right.Value, Math.Max(top.Value, bottom.Value)));
    }

    // The cell under a layer point, the point first pulled into the viewport (a pointer past the edge means the edge
    // cell — the one the auto-scroll is bringing in).
    private (int Row, int Column)? FillCellAt(Point point)
    {
        if (FillViewport() is not { } viewport)
            return null;
        var x = Math.Clamp(point.X, viewport.Left + 1, Math.Max(viewport.Left + 1, viewport.Right - 1));
        var y = Math.Clamp(point.Y, viewport.Top + 1, Math.Max(viewport.Top + 1, viewport.Bottom - 1));

        int? row = null;
        (int Index, double Top)? highest = null;
        (int Index, double Bottom)? lowest = null;
        Control? sample = null;
        foreach (var (index, container) in ShownRows())
        {
            if (LayerBounds(container) is not { } rect)
                continue;
            sample ??= container;
            if (y >= rect.Top && y < rect.Bottom)
                row = index;
            if (highest is null || rect.Top < highest.Value.Top)
                highest = (index, rect.Top);
            if (lowest is null || rect.Bottom > lowest.Value.Bottom)
                lowest = (index, rect.Bottom);
        }
        if (sample is null || highest is null || lowest is null)
            return null;
        row ??= y < highest.Value.Top ? highest.Value.Index : lowest.Value.Index;

        int? column = null;
        int? firstColumn = null, lastColumn = null;
        double firstLeft = double.MaxValue;
        foreach (var cell in RowCells(sample))
        {
            if (LayerBounds(cell) is not { } rect)
                continue;
            if (x >= rect.Left && x < rect.Right)
                column = cell.ColumnIndex;
            if (rect.Left < firstLeft)
            {
                firstLeft = rect.Left;
                firstColumn = cell.ColumnIndex;
            }
            lastColumn = Math.Max(lastColumn ?? cell.ColumnIndex, cell.ColumnIndex);
        }
        if (firstColumn is null || lastColumn is null)
            return null;
        column ??= x < firstLeft ? firstColumn.Value : lastColumn.Value;
        return (row.Value, column.Value);
    }

    // ── The dot

    // Places the dot on the selection's bottom-right corner (hidden when there is nothing to fill or the corner is off
    // screen); during a drag shows the outline and the tip instead.
    private void UpdateFillOverlay()
    {
        if (_fillLayer is null || _fillHandle is null)
            return;

        var viewport = FillViewport();
        if (viewport != _fillClip)
        {
            _fillClip = viewport;
            _fillLayer.Clip = viewport is { } clip ? new RectangleGeometry(clip) : null;
        }

        if (_fillDragging)
        {
            _fillHandle.IsVisible = false;
            UpdateFillPreview();
            return;
        }

        Point? corner = null;
        if (viewport is { } view && FillableSelection() is { } block
            && _body?.ContainerFromIndex(block.Bottom) is { IsVisible: true } container
            && CellIn(container, block.Right) is { } cell && LayerBounds(cell) is { } rect
            && view.Inflate(2).Contains(rect.BottomRight))
        {
            corner = rect.BottomRight;
        }

        if (corner is not { } at)
        {
            _fillHandle.IsVisible = false;
            return;
        }
        var left = at.X - FillHandleHitSize / 2;
        var top = at.Y - FillHandleHitSize / 2;
        if (Canvas.GetLeft(_fillHandle) != left)
            Canvas.SetLeft(_fillHandle, left);
        if (Canvas.GetTop(_fillHandle) != top)
            Canvas.SetTop(_fillHandle, top);
        _fillHandle.IsVisible = true;
    }

    // ── The drag

    // A press on the dot (the table's tunnel handler asks first, so the press never moves the focus off the anchor
    // cell). Returns true when the press was the dot's.
    private bool TryBeginFill(PointerPressedEventArgs e)
    {
        if (!IsInFillLayer(e.Source as Visual))
            return false;
        e.Handled = true;
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed || PlatformKeys.IsContextPress(point.Properties, e.KeyModifiers)
            || FillableSelection() is not { } source)
            return true;
        if (_fillHandle is not null)
            ToolTip.SetIsOpen(_fillHandle, false);

        var toggle = PlatformKeys.IsFillToggle(e.KeyModifiers);
        if (e.ClickCount >= 2)
        {
            FillToEnd(source, toggle);
            return true;
        }

        _fillDragging = true;
        _fillSource = source;
        _fillTarget = null;
        _fillToggle = toggle;
        _dragPoint = e.GetPosition(this);
        e.Pointer.Capture(this);
        UpdateFillOverlay();
        return true;
    }

    private void OnFillPointerMoved(PointerEventArgs e)
    {
        e.Handled = true;
        _dragPoint = e.GetPosition(this);
        _fillToggle = PlatformKeys.IsFillToggle(e.KeyModifiers);
        UpdateFillTarget(_dragPoint);
        UpdateEdgeAutoScroll(_dragPoint);
    }

    private void OnFillPointerReleased(PointerReleasedEventArgs e)
    {
        e.Handled = true;
        _fillToggle = PlatformKeys.IsFillToggle(e.KeyModifiers);
        EndFill(apply: true, e.Pointer);
    }

    // Esc cancels; the toggle key (Ctrl / ⌥) pressed or let go without moving the mouse switches copy ↔ series at once.
    // Other keys are swallowed while the button is held.
    private bool OnFillKey(KeyEventArgs e, bool down)
    {
        if (!_fillDragging)
            return false;
        e.Handled = true;
        if (down && e.Key == Key.Escape)
            CancelFillDrag();
        else if (PlatformKeys.IsFillToggleKey(e.Key))
        {
            _fillToggle = down;
            UpdateFillPreview();
        }
        return true;
    }

    private void OnTunnelKeyUp(object? sender, KeyEventArgs e) => OnFillKey(e, down: false);

    private void OnFillCaptureLost(object? sender, PointerCaptureLostEventArgs e) => CancelFillDrag();

    /// <summary>Drops a fill drag in progress without writing anything (Esc, the view changed under it, the table left).</summary>
    private void CancelFillDrag()
    {
        if (_fillDragging)
            EndFill(apply: false, pointer: null);
    }

    private void EndFill(bool apply, IPointer? pointer)
    {
        var source = _fillSource;
        var target = _fillTarget;
        var toggle = _fillToggle;
        _fillDragging = false;
        _fillTarget = null;
        StopEdgeAutoScroll();
        if (pointer?.Captured == this)
            pointer.Capture(null);
        if (_fillPreview is not null)
            _fillPreview.IsVisible = false;
        if (_fillTip is not null)
            _fillTip.IsVisible = false;
        if (apply && target is { } t)
            ApplyFill(source, t, toggle);
        UpdateFillOverlay();
    }

    // The pointer moved (or the body scrolled under it): work out which cells the drag now adds. The direction is the
    // one the pointer is further out of the source block in; a pointer back inside it adds nothing.
    private void UpdateFillTarget(Point tablePoint)
    {
        if (!_fillDragging || _fillLayer is null)
            return;
        var point = this.TranslatePoint(tablePoint, _fillLayer) ?? tablePoint;
        _fillPointer = point;
        var source = _fillSource;
        FillTarget? target = null;
        if (BlockRect(source) is { } rect && FillCellAt(point) is { } cell)
        {
            var below = point.Y - rect.Bottom;
            var above = rect.Top - point.Y;
            var right = point.X - rect.Right;
            var left = rect.Left - point.X;
            var vertical = Math.Max(below, above);
            var horizontal = Math.Max(right, left);
            if (vertical > 0 || horizontal > 0)
            {
                if (vertical >= horizontal)
                {
                    if (below > 0 && cell.Row > source.Bottom)
                        target = new FillTarget(true, source.Bottom + 1, cell.Row, +1);
                    else if (above > 0 && cell.Row < source.Top)
                        target = new FillTarget(true, cell.Row, source.Top - 1, -1);
                }
                else
                {
                    if (right > 0 && cell.Column > source.Right)
                        target = new FillTarget(false, source.Right + 1, cell.Column, +1);
                    else if (left > 0 && cell.Column < source.Left)
                        target = new FillTarget(false, cell.Column, source.Left - 1, -1);
                }
            }
        }
        _fillTarget = target;
        UpdateFillPreview();
    }

    // The dashed outline round the source and the cells being added, and the tip by the pointer: the value the last of
    // them gets, and what the toggle key would do instead.
    private void UpdateFillPreview()
    {
        if (_fillPreview is null || _fillTip is null || _fillLayer is null)
            return;
        if (!_fillDragging || _fillTarget is not { } target)
        {
            _fillPreview.IsVisible = false;
            _fillTip.IsVisible = false;
            return;
        }

        if (BlockRect(Union(_fillSource, target)) is { } rect)
        {
            Canvas.SetLeft(_fillPreview, rect.X);
            Canvas.SetTop(_fillPreview, rect.Y);
            _fillPreview.Width = rect.Width;
            _fillPreview.Height = rect.Height;
            _fillPreview.IsVisible = true;
        }
        else
            _fillPreview.IsVisible = false;

        if (_fillTipValue is null || _fillTipHint is null || Localization is null || FillTip(_fillSource, target) is not { } tip)
        {
            _fillTip.IsVisible = false;
            return;
        }
        _fillTipValue.Text = tip.Value switch
        {
            null when tip.Mixed => Localization.Get("Sheet.Fill.Mixed"),
            null => Localization.Get("Sheet.Fill.UniqueNoSeries"),
            { Length: 0 } => Localization.Get("Sheet.Fill.Empty"),
            var value => value,
        };
        _fillTipHint.Text = tip.Series is { } series
            ? string.Format(Localization.Get(series ? "Sheet.Fill.ToCopy" : "Sheet.Fill.ToSeries"), PlatformKeys.FillToggleName())
            : string.Empty;
        _fillTipHint.IsVisible = tip.Series is not null;
        var size = _fillTip.DesiredSize;
        var bounds = _fillLayer.Bounds.Size;
        Canvas.SetLeft(_fillTip, Math.Max(0, Math.Min(_fillPointer.X + 14, bounds.Width - size.Width - 2)));
        Canvas.SetTop(_fillTip, Math.Max(0, Math.Min(_fillPointer.Y + 18, bounds.Height - size.Height - 2)));
        _fillTip.IsVisible = true;
    }

    private static CellBlock Union(CellBlock source, FillTarget target) => target.Vertical
        ? new CellBlock(Math.Min(source.Top, target.From), Math.Max(source.Bottom, target.To), source.Left, source.Right)
        : new CellBlock(source.Top, source.Bottom, Math.Min(source.Left, target.From), Math.Max(source.Right, target.To));

    // The value the last cell of the drag (the one under the pointer) gets, in the first column that takes the fill (a
    // drag down / up) or the first row (right / left); Series = whether that is the series (null: no series to switch to).
    private (string? Value, bool? Series, bool Mixed)? FillTip(CellBlock source, FillTarget target)
    {
        var columns = LeafColumns();
        var last = target.Step > 0 ? target.To : target.From;
        if (target.Vertical)
        {
            for (var c = source.Left; c <= source.Right && c < columns.Count; c++)
            {
                var column = columns[c];
                if (!IsFillable(column))
                    continue;
                if (AnyMixed(source, column))
                    return (null, null, true);
                var values = SourceValues(source, column);
                var pattern = SheetFillSeries.Detect(values);
                return TipFor(pattern, column, values, last - source.Top);
            }
            return null;
        }

        if (last >= columns.Count || !IsFillable(columns[last]) || source.Top >= _sortedItems.Count)
            return null;
        if (RowMixed(source, _sortedItems[source.Top], columns))
            return (null, null, true);
        var rowValues = SourceValues(source, _sortedItems[source.Top], columns);
        return TipFor(SheetFillSeries.Detect(rowValues), columns[last], rowValues, last - source.Left);
    }

    // The tip for one cell: its value (null: the column won't take it — repeated values in a column of unique ones) and
    // whether the toggle would switch it (null: it wouldn't). Mixed: the source holds a «різні», so nothing is filled.
    private (string? Value, bool? Series, bool Mixed) TipFor(SheetFillSeries pattern, SheetColumn column, IReadOnlyList<string> values, long position)
    {
        if (FillMode(pattern, column, values, _fillToggle) is not { } series)
            return (null, null, false);
        return (pattern.ValueAt(position, series), ToggleMatters(pattern, column) ? series : null, false);
    }

    // A column's source values, top to bottom.
    private List<string> SourceValues(CellBlock source, SheetColumn column)
    {
        var values = new List<string>();
        for (var r = source.Top; r <= source.Bottom && r < _sortedItems.Count; r++)
            values.Add(FillSourceText(column, _sortedItems[r]));
        return values;
    }

    // A row's source values, left to right.
    private static List<string> SourceValues(CellBlock source, object? row, List<SheetColumn> columns)
    {
        var values = new List<string>();
        for (var c = source.Left; c <= source.Right && c < columns.Count; c++)
            values.Add(FillSourceText(columns[c], row));
        return values;
    }

    // ── Writing

    // Double click on the dot: down to the last row of the view (filtered-out rows are not in it, so they stay as they are).
    private void FillToEnd(CellBlock source, bool toggle)
    {
        if (source.Bottom >= _sortedItems.Count - 1)
            return;
        ApplyFill(source, new FillTarget(true, source.Bottom + 1, _sortedItems.Count - 1, +1), toggle);
    }

    private void ApplyFill(CellBlock source, FillTarget target, bool toggle)
    {
        var writes = FillWrites(source, target, toggle);
        if (writes.Count > 0)
        {
            // The batch lets a page refuse a taken chip / number once for the whole fill instead of asking per row.
            using (SheetFillBatch.Begin())
            using (FillGesture(writes))
                foreach (var (column, row, text) in writes)
                    WriteFillCell(column, row, text);
        }
        SelectFilledBlock(Union(source, target), target);
    }

    // Every cell the fill writes and its text. A drag down / up fills each column of the selection from its own source
    // cells; right / left fills each row from its own. Columns that take no fill are skipped.
    private List<(SheetColumn Column, object Row, string Text)> FillWrites(CellBlock source, FillTarget target, bool toggle)
    {
        var writes = new List<(SheetColumn, object, string)>();
        var columns = LeafColumns();
        if (target.Vertical)
        {
            for (var c = source.Left; c <= source.Right && c < columns.Count; c++)
            {
                var column = columns[c];
                if (!IsFillable(column) || AnyMixed(source, column))
                    continue;
                var values = SourceValues(source, column);
                var pattern = SheetFillSeries.Detect(values);
                if (FillMode(pattern, column, values, toggle) is not { } series)
                    continue;
                // A cell its row greys out keeps its value; the series still counts it, as Excel counts a skipped row.
                for (var r = target.From; r <= target.To && r < _sortedItems.Count; r++)
                    if (_sortedItems[r] is { } row && IsCellEnabled(column, row))
                        writes.Add((column, row, pattern.ValueAt(r - source.Top, series)));
            }
            return writes;
        }

        for (var r = source.Top; r <= source.Bottom && r < _sortedItems.Count; r++)
        {
            if (_sortedItems[r] is not { } row || RowMixed(source, row, columns))
                continue;
            var values = SourceValues(source, row, columns);
            var pattern = SheetFillSeries.Detect(values);
            for (var c = target.From; c <= target.To && c < columns.Count; c++)
            {
                var column = columns[c];
                if (!IsFillable(column) || !IsCellEnabled(column, row) || FillMode(pattern, column, values, toggle) is not { } series)
                    continue;
                writes.Add((column, row, pattern.ValueAt(c - source.Left, series)));
            }
        }
        return writes;
    }

    // One undo step: «Заповнення «Колонка» (клітинок: N)», or the cell's own label for a single cell.
    private IDisposable FillGesture(List<(SheetColumn Column, object Row, string Text)> writes)
    {
        if (Localization is null)
            return UndoGesture.Begin();
        if (writes.Count == 1)
            return UndoGesture.Begin(UndoCellLabel(writes[0].Column, writes[0].Row));
        var column = writes[0].Column;
        return UndoGesture.Begin(writes.TrueForAll(w => ReferenceEquals(w.Column, column))
            ? string.Format(Localization.Get("Undo.Label.Fill"), ColumnTitle(column), writes.Count)
            : string.Format(Localization.Get("Undo.Label.FillCells"), writes.Count));
    }

    // Writes one cell the way a paste does: a flag, an option picked by its label (no match — left alone), or text.
    private static void WriteFillCell(SheetColumn column, object row, string text)
    {
        if (column.CheckPaste)
        {
            if (column.PastePath is { } flagPath && TryParseFlag(text, out var flag))
                SetFlagPath(row, flagPath, flag);
            return;
        }
        if (column.IsComboPaste)
        {
            var label = text.Trim();
            if (label.Length > 0 && ResolveComboOption(row, column, label) is { } option)
                SetOptionPath(row, column.ComboSelectedPath!, option);
            return;
        }
        if (column.PastePath is { } path)
            SetStringPath(row, path, text);
    }

    // After a fill the whole block — source and added cells — is selected, as in Excel. The anchor (the focused cell) must
    // be a corner of it: it stays where it was when it is, else it moves to the source's far edge.
    private void SelectFilledBlock(CellBlock block, FillTarget target)
    {
        if (_anchorRow < 0 || block.Bottom >= _sortedItems.Count)
            return;
        var anchorRow = _anchorRow == block.Top || _anchorRow == block.Bottom
            ? _anchorRow
            : target.Vertical && target.Step < 0 ? block.Bottom : block.Top;
        var anchorCol = _focusedColumn == block.Left || _focusedColumn == block.Right
            ? _focusedColumn
            : !target.Vertical && target.Step < 0 ? block.Right : block.Left;
        var moved = anchorRow != _anchorRow || anchorCol != _focusedColumn;
        if (anchorRow != _anchorRow && _sortedItems[anchorRow] is { } row)
            SelectedItem = row;
        _anchorRow = anchorRow;
        _focusedColumn = anchorCol;
        ExtendRangeTo(anchorRow == block.Top ? block.Bottom : block.Top, anchorCol == block.Left ? block.Right : block.Left);
        if (moved)
            Dispatcher.UIThread.Post(FocusSelectedRowCell, DispatcherPriority.Loaded);
    }
}
