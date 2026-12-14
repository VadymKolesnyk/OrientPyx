using OrientPyx.Localization;
using OrientPyx.Presentation.Controls;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// The rows a table action (bulk edit, numbering, chips, statement, export …) works on. Several selected rows ⇒
/// <see cref="ActionScopeViewModel"/> asks: every row the filter shows, or only the selected ones. One selected
/// row (or none) is just the cursor, so the filtered rows are used without asking.
/// </summary>
public static class ActionRows
{
    /// <summary>The chosen rows in on-screen order, or null when the user cancelled the question.</summary>
    public static async Task<IReadOnlyList<object?>?> ResolveAsync(
        IDialogService dialogs, ILocalizationService localization, SheetTable table, ActionScopeUnit unit)
    {
        ArgumentNullException.ThrowIfNull(table);
        var filtered = table.VisibleItems.ToList();
        var selected = table.SelectedRowItems;
        if (selected.Count <= 1)
            return filtered;

        var scope = await dialogs.ShowActionScopeAsync(
            new ActionScopeViewModel(localization, unit, filtered.Count, selected.Count));
        return scope switch
        {
            null => null,
            ActionScope.Selection => [.. selected],
            _ => filtered,
        };
    }
}
