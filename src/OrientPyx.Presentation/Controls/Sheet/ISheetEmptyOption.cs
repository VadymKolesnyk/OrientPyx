namespace OrientPyx.Presentation.Controls;

/// <summary>
/// An option of a table's option-list column that may stand for «no value» — the «(немає)» region, club, ДЮСШ or rank.
/// Clearing the cells of a selection (Delete / Backspace over several cells, see <c>SheetTable.Clear.cs</c>) selects the
/// row's option whose <see cref="IsEmpty"/> is true; a column whose options have none keeps its value.
/// </summary>
public interface ISheetEmptyOption
{
    /// <summary>True for the option that means «no value».</summary>
    bool IsEmpty { get; }
}
