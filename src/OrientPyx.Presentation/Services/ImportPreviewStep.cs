using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// The confirmation shared by the UOF and CSV participant imports. For an all-days import that keeps the current
/// roster it asks the editor what the file would do (<see cref="ImportPreview"/>) and shows it in
/// <see cref="ImportPreviewViewModel"/>: the user unticks rows to leave out and ticks the athletes the file no
/// longer lists to delete them. A day-scoped import, a clear-first import, or a file that changes nothing skip
/// the modal.
/// </summary>
internal static class ImportPreviewStep
{
    /// <summary>The rows to import (a new group pointed at an existing one is already renamed), the scope to import with
    /// (rows left out) and the athletes to delete after the import, or null when the user cancelled.</summary>
    public static async Task<(UofParticipantData Data, ParticipantImportScope Scope, IReadOnlyList<Guid> DeleteIds)?> ResolveAsync(
        UofParticipantData data,
        bool clearFirst,
        ParticipantImportScope scope,
        ICompetitionEditorService editor,
        IDialogService dialogs,
        IBusyService busy,
        ILocalizationService localization)
    {
        if (scope.Mode != ParticipantImportMode.AllDays || clearFirst)
            return (data, scope, []);

        var preview = await busy.RunAsync(() => editor.PreviewParticipantImportAsync(data, scope));
        if (preview.IsEmpty)
            return (data, scope, []);

        var decision = await dialogs.ShowImportPreviewAsync(new ImportPreviewViewModel(localization, preview));
        if (decision is null)
            return null;

        return (WithGroups(data, decision.GroupNames), scope.WithExcludedRows(decision.ExcludedRows).WithUpdatePayment(decision.UpdatePayment),
            decision.DeleteParticipantIds);
    }

    // «M21» → «Ч21»: the rows of a group the user pointed at an existing one go into that group.
    private static UofParticipantData WithGroups(UofParticipantData data, IReadOnlyDictionary<string, string> names)
    {
        if (names.Count == 0)
            return data;
        string Of(string group) => names.GetValueOrDefault(GroupNameMatch.Key(group), group);
        return data with
        {
            Participants = data.Participants.Select(p => p with { Group = Of(p.Group), RelayGroup = Of(p.RelayGroup) }).ToList()
        };
    }

    /// <summary>Deletes the athletes the user ticked in the «missing from the file» block (after the import).</summary>
    public static async Task DeleteAsync(IReadOnlyList<Guid> ids, ICompetitionEditorService editor, IBusyService busy)
    {
        if (ids.Count == 0)
            return;

        await busy.RunAsync(async () =>
        {
            foreach (var id in ids)
                await editor.DeleteParticipantAsync(id);
        });
    }
}
