using System.Globalization;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.Operations;

/// <summary>
/// Decides whether the first row of a CSV / Excel table is a header (column captions) or already a participant —
/// the import window's «Перший рядок — заголовки колонок» starts from this guess. Pure: reads only the cells.
/// The evidence, in order:
/// <list type="number">
/// <item>two or more cells name a field the import knows (the header hints, an additional field's name) and the
/// column below does not repeat that word — a header for sure;</item>
/// <item>otherwise one vote per column: a header for a text cell over a column of numbers or dates («Рік» over
/// 1990, 2004…) and for one known caption; data for a cell of the same kind as its column (a number over numbers)
/// or one that recurs in its column (a group, a club), and for two equal cells in the row (captions differ);</item>
/// <item>a tie (nothing to go by) keeps the usual layout — a header.</item>
/// </list>
/// A table of one row is a header only when it names a field. The user can always switch it in the window.
/// </summary>
public static class CsvHeaderDetector
{
    // How many body rows are looked at: enough to see what a column holds, cheap for a long file.
    private const int SampleRows = 200;

    // The share of a column's body cells of one kind that makes it that kind's column.
    private const double KindShare = 0.8;

    /// <summary>True when <paramref name="first"/> looks like the captions of the columns of <paramref name="body"/>.</summary>
    /// <param name="first">The first row of the file.</param>
    /// <param name="body">The rows after it.</param>
    /// <param name="fields">The additional fields the import can fill (their names are captions too).</param>
    public static bool HasHeader(
        IReadOnlyList<string> first,
        IReadOnlyList<IReadOnlyList<string>> body,
        IReadOnlyList<ImportField>? fields = null)
    {
        fields ??= [];
        var sample = body.Take(SampleRows).ToList();
        var known = 0;
        int headerVotes = 0, dataVotes = 0;
        for (var c = 0; c < first.Count; c++)
        {
            var cell = first[c].Trim();
            if (cell.Length == 0)
                continue;
            var column = sample.Select(r => c < r.Count ? r[c].Trim() : string.Empty).Where(v => v.Length > 0).ToList();
            if (NamesAField(cell, fields) && column.Count(v => NamesAField(v, fields)) < Math.Max(1, column.Count * 0.3))
                known++;
            if (column.Count == 0)
                continue;

            var kind = KindOf(cell);
            var columnKind = DominantKind(column);
            if (columnKind is Kind.Number or Kind.Date)
            {
                if (kind == Kind.Text)
                    headerVotes++;
                else if (kind == columnKind)
                    dataVotes++;
            }
            else if (columnKind == Kind.Text && column.Contains(cell, TextKey.Comparer))
                dataVotes++;
        }

        if (known >= 2)
            return true;
        if (sample.Count == 0)
            return known >= 1;
        var captions = first.Where(v => v.Trim().Length > 0).ToList();
        if (captions.Distinct(TextKey.Comparer).Count() < captions.Count)
            dataVotes++;
        headerVotes += known;
        return headerVotes >= dataVotes;
    }

    /// <summary>
    /// True when <paramref name="caption"/> names an import target: a built-in field's hint (a short hint such as «№»
    /// or «si» only as the whole caption, a longer one anywhere in it), «Ім'я», or an additional field's name.
    /// </summary>
    public static bool NamesAField(string caption, IReadOnlyList<ImportField> fields)
    {
        var key = new string(caption.Where(ch => !char.IsWhiteSpace(ch)).ToArray()).ToLowerInvariant();
        if (key.Length == 0)
            return false;
        if (CsvParticipantMapper.IsFirstNameCaption(caption) || fields.Any(f => f.Matches(caption)))
            return true;
        foreach (var target in ImportTarget.Builtins.Concat(ImportTarget.Relay))
            foreach (var hint in CsvParticipantMapper.Hints(target))
                if (hint.Length >= 4 ? key.Contains(hint, StringComparison.Ordinal) : key == hint)
                    return true;
        return false;
    }

    private enum Kind
    {
        Text,
        Number,
        Date
    }

    // The kind of at least KindShare of the values; null for a mixed column.
    private static Kind? DominantKind(IReadOnlyList<string> values)
    {
        foreach (var kind in (Kind[])[Kind.Number, Kind.Date, Kind.Text])
            if (values.Count(v => KindOf(v) == kind) >= values.Count * KindShare)
                return kind;
        return null;
    }

    private static Kind KindOf(string value)
    {
        if (CsvValues.IsDate(value))
            return Kind.Date;
        return decimal.TryParse(value.Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out _)
            ? Kind.Number
            : Kind.Text;
    }
}
