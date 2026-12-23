namespace OrientPyx.Presentation.ViewModels;

/// <summary>
/// A one-time request to show a row the user has just added: the page or dialog sets it, and the table holding the row
/// (<c>SheetTable.AddedRow</c>) scrolls to it, focuses its first editable cell and marks the request done — so a page
/// opened again does not jump to an old row, and the request keeps no deleted row alive.
/// </summary>
public sealed class AddedRow(object row)
{
    /// <summary>The row to show; null once shown.</summary>
    public object? Row { get; private set; } = row;

    /// <summary>Marks the request done.</summary>
    public void Done() => Row = null;
}
