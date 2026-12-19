using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// The two IOF list imports of the set-up pages: <c>ClassList</c> → the day's groups («Групи → Імпорт з XML» on a ClassList
/// file) and <c>OrganisationList</c> → clubs and regions («Імпорт з IOF XML» on «Регіони» and «Клуби»). Each reads the
/// file, shows the counts the editor works out without writing («Буде додано…»), and on OK writes through the page's
/// undo step (<paramref name="undoable"/>), so Ctrl+Z takes the whole import back.
/// </summary>
public static class IofListImport
{
    /// <summary>A ClassList: preview, then the groups added / filled on the current day. True when it wrote.</summary>
    public static async Task<bool> ClassesAsync(
        string xml, ILocalizationService localization, ICompetitionEditorService editor, IDialogService dialogs,
        IBusyService busy, Func<Func<Task>, Task> undoable)
    {
        var classes = IofListReader.ReadClassList(xml);
        if (classes is null || classes.Count == 0)
        {
            await MessageAsync(localization, dialogs, "IofLists.Classes.Title", "IofLists.Classes.Empty");
            return false;
        }

        var preview = await busy.RunAsync(() => editor.ImportClassListAsync(classes, apply: false));
        if (preview.Added + preview.Updated == 0)
        {
            await MessageAsync(localization, dialogs, "IofLists.Classes.Title", "IofLists.Classes.Nothing", preview.Unchanged);
            return false;
        }
        if (!await ConfirmAsync(localization, dialogs, "IofLists.Classes.Title", "IofLists.Classes.Preview",
                preview.Added, preview.Updated, preview.Unchanged))
            return false;

        await undoable(() => busy.RunAsync(() => editor.ImportClassListAsync(classes, apply: true)));
        return true;
    }

    /// <summary>An OrganisationList: preview, then the new clubs and regions added. True when it wrote.</summary>
    public static async Task<bool> OrganisationsAsync(
        string xml, ILocalizationService localization, ICompetitionEditorService editor, IDialogService dialogs,
        IBusyService busy, Func<Func<Task>, Task> undoable)
    {
        // Another kind of IOF / UOF file: name the page that imports it.
        if (await WrongXmlFileHint.ShowAsync(xml, localization, dialogs, XmlImportPage.Organisations))
            return false;
        var organisations = IofListReader.ReadOrganisationList(xml);
        if (organisations is null || organisations.Count == 0)
        {
            await MessageAsync(localization, dialogs, "IofLists.Organisations.Title", "IofLists.Organisations.Empty");
            return false;
        }

        var preview = await busy.RunAsync(() => editor.ImportOrganisationsAsync(organisations, apply: false));
        if (preview.ClubsAdded + preview.RegionsAdded == 0)
        {
            await MessageAsync(localization, dialogs, "IofLists.Organisations.Title", "IofLists.Organisations.Nothing",
                preview.Existing);
            return false;
        }
        if (!await ConfirmAsync(localization, dialogs, "IofLists.Organisations.Title", "IofLists.Organisations.Preview",
                preview.ClubsAdded, preview.RegionsAdded, preview.Existing))
            return false;

        await undoable(() => busy.RunAsync(() => editor.ImportOrganisationsAsync(organisations, apply: true)));
        return true;
    }

    private static Task<bool> ConfirmAsync(
        ILocalizationService localization, IDialogService dialogs, string titleKey, string messageKey, params object[] args) =>
        dialogs.ConfirmAsync(new ConfirmDialogViewModel(localization, titleKey, messageKey, confirmKey: "IofLists.Import")
        {
            MessageArgs = args,
            IsDestructive = false
        });

    private static Task MessageAsync(
        ILocalizationService localization, IDialogService dialogs, string titleKey, string messageKey, params object[] args) =>
        dialogs.ConfirmAsync(new ConfirmDialogViewModel(localization, titleKey, messageKey, confirmKey: "Common.Ok")
        {
            MessageArgs = args,
            IsDestructive = false,
            IsMessage = true
        });
}
