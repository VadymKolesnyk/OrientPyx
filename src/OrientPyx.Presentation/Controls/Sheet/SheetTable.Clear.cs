using System.Collections;
using Avalonia.Input;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.Services.Undo;

namespace OrientPyx.Presentation.Controls;

// ── Clearing the selected cells (Delete / Backspace over a range)
// With several cells selected, Delete and Backspace empty every cell of the selection that takes a paste, as one undo
// step: a text column gets an empty text, a date column (the birth date) none, a flag column is unticked, an option list
// takes its «no value» option (ISheetEmptyOption — «(немає)» region / club / ДЮСШ / rank, «автоматично» status), and a
// column with a writer of its own (SheetColumn.CanClear / Clear, checked first) uses it — the group becomes «без групи», the
// runner stays on the day; a merged «Мандатка» cell of a per-day block (chip, payment, start time, the flags, the status)
// is emptied on every open member day, «різні» included, a closed day keeping its own. A read-only cell, a cell its row
// disables (SheetColumn.EnabledPath — a closed day or one the participant doesn't run, on the roster), an option list with
// no empty option and a cell already empty stay as they are. The rows stay: deleting a row is the gesture of a single selected cell
// (OnBubbleKeyDown), and Backspace on a single cell still empties it and opens it for typing.
public sealed partial class SheetTable
{
    // Delete (and its macOS form Cmd+Backspace) or a plain Backspace.
    private static bool IsClearRangeKey(Key key, KeyModifiers modifiers) =>
        PlatformKeys.IsDeleteRowKey(key, modifiers)
        || (key == Key.Back && !PlatformKeys.HasCommand(modifiers) && !modifiers.HasFlag(KeyModifiers.Alt));

    /// <summary>Empties every clearable cell of the selected range (see the file header); false when nothing changed.</summary>
    internal bool ClearSelectedCells()
    {
        if (IsLocked || !HasRange)
            return false;

        var columns = new List<SheetColumn>();
        foreach (var band in _visibleBands)
            columns.AddRange(band.Columns);

        var activeRow = _activeRow >= 0 ? _activeRow : _anchorRow;
        var activeCol = _activeCol >= 0 ? _activeCol : _focusedColumn;
        var top = Math.Max(0, Math.Min(_anchorRow, activeRow));
        var bottom = Math.Min(Math.Max(_anchorRow, activeRow), _sortedItems.Count - 1);
        var left = Math.Max(0, Math.Min(_focusedColumn, activeCol));
        var right = Math.Min(Math.Max(_focusedColumn, activeCol), columns.Count - 1);

        var clears = new List<(SheetColumn Column, object Row)>();
        for (var r = top; r <= bottom; r++)
        {
            if (_sortedItems[r] is not { } row)
                continue;
            for (var c = left; c <= right; c++)
                if (NeedsClear(columns[c], row))
                    clears.Add((columns[c], row));
        }
        if (clears.Count == 0)
            return false;

        using (ClearGesture(clears))
            foreach (var (column, row) in clears)
                ClearCell(column, row);
        return true;
    }

    // The cell takes a write (a paste path or an option list), its row lets it be edited, and it holds a value.
    private static bool NeedsClear(SheetColumn column, object row)
    {
        if (column.Kind == SheetCellKind.Actions)
            return false;
        // A writer of its own decides alone: a merged «Мандатка» cell empties the open days even while another of its days
        // is closed (which shuts its editor — EnabledPath — but not the clearing of what may go).
        if (column.CanClear is { } canClear)
            return column.Clear is not null && canClear(row);
        if (column.EnabledPath is { } enabled && ReadPath(row, enabled) is false)
            return false;
        if (column.IsComboPaste)
            return ReadPath(row, column.ComboSelectedPath!) is { } selected
                   && selected is not ISheetEmptyOption { IsEmpty: true }
                   && EmptyOption(row, column) is not null;
        if (column.PastePath is not { } path)
            return false;
        if (column.CheckPaste)
            return ReadPath(row, path) is true;
        // A text, or a date (the birth date, written through the same path: a blank clears it).
        return ReadPath(row, path) is string { Length: > 0 } or DateTimeOffset;
    }

    private static void ClearCell(SheetColumn column, object row)
    {
        if (column.Clear is { } clear)
        {
            clear(row);
            return;
        }
        if (column.IsComboPaste)
        {
            if (EmptyOption(row, column) is { } empty)
                SetOptionPath(row, column.ComboSelectedPath!, empty);
            return;
        }
        if (column.PastePath is not { } path)
            return;
        if (column.CheckPaste)
            SetFlagPath(row, path, false);
        else
            SetStringPath(row, path, string.Empty);
    }

    // The row's «no value» option of an option-list column, or null when the list has none (it then keeps its value).
    private static object? EmptyOption(object row, SheetColumn column)
    {
        if (ReadPath(row, column.ComboItemsPath!) is not IEnumerable options)
            return null;
        foreach (var option in options)
            if (option is ISheetEmptyOption { IsEmpty: true })
                return option;
        return null;
    }

    // One undo step: «Очищення «Колонка» (клітинок: N)» for one column, «Очищення (клітинок: N)» for several, the
    // cell's own label for a single cell.
    private IDisposable ClearGesture(List<(SheetColumn Column, object Row)> clears)
    {
        if (Localization is null)
            return UndoGesture.Begin();
        if (clears.Count == 1)
            return UndoGesture.Begin(UndoCellLabel(clears[0].Column, clears[0].Row));
        var column = clears[0].Column;
        return UndoGesture.Begin(clears.TrueForAll(c => ReferenceEquals(c.Column, column))
            ? string.Format(Localization.Get("Undo.Label.Clear"), ColumnTitle(column), clears.Count)
            : string.Format(Localization.Get("Undo.Label.ClearCells"), clears.Count));
    }
}
