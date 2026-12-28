using System.Globalization;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// «Аналіз старту», opened from «Учасники → Дії» and from the three «Жеребкування» pages: reads the day's start order, shows
/// the dialog and writes the changed start times in one batch. The page asks for an editable day before and refreshes itself after.
/// </summary>
public interface IStartOrderFlow
{
    /// <summary>The start times written; null when nothing was changed.</summary>
    Task<IReadOnlyList<DrawStartAssignment>?> RunAsync(Guid dayId);
}

/// <inheritdoc />
public sealed class StartOrderFlow(
    ILocalizationService localization,
    ICompetitionEditorService editor,
    IDialogService dialogs,
    IBusyService busy,
    IActivityLog log,
    IUiPreferencesService preferences) : IStartOrderFlow
{
    public async Task<IReadOnlyList<DrawStartAssignment>?> RunAsync(Guid dayId)
    {
        var data = await busy.RunAsync(() => editor.GetStartOrderDataAsync(dayId));
        if (data.Groups.Count == 0)
        {
            await dialogs.ConfirmAsync(new ConfirmDialogViewModel(
                localization,
                titleKey: "Participants.StartOrder.Title",
                messageKey: "Participants.StartOrder.NoGroups",
                confirmKey: "Common.Ok",
                cancelKey: "Common.Ok"));
            return null;
        }

        var assignments = await dialogs.ShowStartOrderAsync(new StartOrderViewModel(localization, data, preferences));
        if (assignments is null || assignments.Count == 0)
            return null;

        await busy.RunAsync(() => editor.SaveDrawStartTimesAsync(assignments));
        log.Action(string.Format(
            CultureInfo.CurrentCulture,
            localization.Get("Participants.StartOrder.Log.Saved"),
            assignments.Count));
        return assignments;
    }
}
