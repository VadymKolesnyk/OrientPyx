using OrientPyx.BusinessLogic.Services;
using OrientPyx.BusinessLogic.Services.Text;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.ViewModels;

// A file dropped onto the window (Views/MainWindow.FileDrop.cs): recognized by its content and imported by the page it
// belongs to, which is opened first unless the shown page takes such files itself.
public sealed partial class MainWindowViewModel
{
    private readonly ImportFileRecognizer _fileRecognizer;

    /// <summary>A competition is open and its data can be written (a station has its host).</summary>
    public bool CanImportFiles => IsEventSelected && _shell.NetworkNotices.IsOnline;

    /// <summary>Imports a dropped file; null bytes = it could not be read.</summary>
    public async Task ImportDroppedFileAsync(string fileName, byte[]? bytes)
    {
        if (!CanImportFiles)
            return;
        if (bytes is null)
        {
            await ShowFileMessageAsync("Import.Drop.Unreadable", fileName);
            return;
        }

        var kind = await _busy.RunAsync(() => Task.FromResult(_fileRecognizer.Recognize(bytes)));
        _log.Action($"Dropped file recognized as {kind}");
        switch (kind)
        {
            case ImportFileKind.Courses when _shell.SelectedPage is ControlPointsViewModel:
                if (await _controlPoints.EnsureDayEditableForActionAsync())
                    await _controlPoints.ImportFromXmlAsync(XmlEncodingReader.DecodeXml(bytes), fileName, bytes);
                break;

            case ImportFileKind.Courses or ImportFileKind.Classes:
                if (await OpenForImportAsync(_groups, OpenGroupsAsync))
                    await _groups.ImportFromXmlAsync(XmlEncodingReader.DecodeXml(bytes), fileName, bytes);
                break;

            case ImportFileKind.Organisations when _shell.SelectedPage is RegionsViewModel:
                await _regions.ImportOrganisationsAsync(XmlEncodingReader.DecodeXml(bytes));
                break;

            case ImportFileKind.Organisations:
                if (_shell.SelectedPage is not ClubsViewModel)
                    await OpenClubsAsync();
                await _clubs.ImportOrganisationsAsync(XmlEncodingReader.DecodeXml(bytes));
                break;

            case ImportFileKind.ParticipantsXml:
                if (await OpenForImportAsync(_participants, OpenParticipantsAsync))
                    await _participants.ImportFromXmlAsync(XmlEncodingReader.DecodeXml(bytes));
                break;

            case ImportFileKind.ParticipantsTable:
                await ImportTableAsync(bytes);
                break;

            case ImportFileKind.UnknownTable:
                if (await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
                        Localization, "Import.Drop.Title", "Import.Drop.UnknownTable", confirmKey: "Import.Drop.MapColumns")
                    {
                        MessageArgs = [fileName],
                        IsDestructive = false
                    }))
                    await ImportTableAsync(bytes);
                break;

            case ImportFileKind.Readout:
                await OfferReadoutPagesAsync(fileName);
                break;

            case ImportFileKind.UnsupportedXml:
                await WrongXmlFileHint.ShowAsync(XmlEncodingReader.DecodeXml(bytes), Localization, _dialogs);
                break;

            default:
                await ShowFileMessageAsync("Import.Drop.Unknown", fileName);
                break;
        }
    }

    private async Task ImportTableAsync(byte[] bytes)
    {
        if (!await OpenForImportAsync(_participants, OpenParticipantsAsync))
            return;
        if (ImportFileRecognizer.IsWorkbook(bytes))
            await _participants.ImportFromXlsxAsync(bytes);
        else
            await _participants.ImportFromCsvAsync(CsvEncodingReader.Decode(bytes));
    }

    // Shows the page (as it is when it is shown already); false when its day is closed, which it explains.
    private async Task<bool> OpenForImportAsync(PageViewModelBase page, Func<Task> open)
    {
        if (!ReferenceEquals(_shell.SelectedPage, page))
            await open();
        return await page.EnsureDayEditableForActionAsync();
    }

    // A read-out file is watched, not imported: which page watches it (and from when) stays the user's choice there.
    private async Task OfferReadoutPagesAsync(string fileName)
    {
        var choice = await _dialogs.ChooseAsync(new ConfirmDialogViewModel(
            Localization, "Import.Drop.Title", "Import.Drop.Readout", confirmKey: "Import.Drop.OpenFinish")
        {
            MessageArgs = [fileName],
            AlternateKey = "Import.Drop.OpenChips",
            IsDestructive = false
        });
        if (choice == ConfirmDialogResult.Confirm)
            await OpenFinishReadAsync();
        else if (choice == ConfirmDialogResult.Alternate)
            await OpenChipsAsync();
    }

    private Task ShowFileMessageAsync(string messageKey, string fileName) =>
        _dialogs.ConfirmAsync(new ConfirmDialogViewModel(Localization, "Import.Drop.Title", messageKey, confirmKey: "Common.Ok")
        {
            MessageArgs = [fileName],
            IsDestructive = false,
            IsMessage = true
        });
}
