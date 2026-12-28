namespace OrientPyx.Presentation.Controls;

/// <summary>Keeps the widths of the participant tables' columns when their bands are built anew.</summary>
internal static class ColumnWidths
{
    /// <summary>
    /// Gives every column of <paramref name="next"/> the width the column with the same <see cref="SheetColumn.Key"/> had
    /// in <paramref name="previous"/>; a column that was not there keeps its built one. By key, never by position: a
    /// column that comes or goes (relay, «Бали», a block collapsed) would shift the widths onto its neighbours.
    /// </summary>
    public static void Carry(IReadOnlyList<SheetBand>? previous, IReadOnlyList<SheetBand> next)
    {
        if (previous is null)
            return;

        var widths = new Dictionary<string, double>();
        foreach (var column in previous.SelectMany(b => b.Columns))
            if (!string.IsNullOrEmpty(column.Key))
                widths[column.Key] = column.Width;

        foreach (var column in next.SelectMany(b => b.Columns))
            if (!string.IsNullOrEmpty(column.Key) && widths.TryGetValue(column.Key, out var width))
                column.Width = width;
    }
}
