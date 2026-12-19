using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// An XML import given another page's file: instead of a format error, a message naming the page that imports it
/// («Це файл учасників … — «Учасники → Імпорт з файлу»»), or saying that the program does not import such a list.
/// </summary>
public static class WrongXmlFileHint
{
    /// <summary>Shows the message when the file is a known kind none of <paramref name="accepted"/>; true when it did (the
    /// caller stops). An unknown file is left to the caller's own error.</summary>
    public static async Task<bool> ShowAsync(
        string xml, ILocalizationService localization, IDialogService dialogs, params XmlImportPage[] accepted)
    {
        var root = IofListReader.RootName(xml);
        var page = XmlImportPages.Of(root);
        if (page == XmlImportPage.Unknown || accepted.Contains(page))
            return false;

        var messageKey = page switch
        {
            XmlImportPage.Participants => "Import.WrongPage.Participants",
            XmlImportPage.Courses => "Import.WrongPage.Courses",
            XmlImportPage.Classes => "Import.WrongPage.Classes",
            XmlImportPage.Organisations => "Import.WrongPage.Organisations",
            _ => "Import.WrongPage.Unsupported"
        };
        await dialogs.ConfirmAsync(new ConfirmDialogViewModel(localization, "Import.WrongPage.Title", messageKey, confirmKey: "Common.Ok")
        {
            MessageArgs = [root ?? string.Empty],
            IsDestructive = false,
            IsMessage = true
        });
        return true;
    }
}
