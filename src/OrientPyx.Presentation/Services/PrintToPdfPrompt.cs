using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// The save dialog of «OrientPyx Print to PDF» (macOS / Linux): asked by the print services when that printer is
/// chosen, shown over the main window on the UI thread, the file name suggested per printout.
/// </summary>
public sealed class PrintToPdfPrompt(ILocalizationService localization) : IPrintToPdfPrompt
{
    private static readonly FilePickerFileType PdfType = new("PDF") { Patterns = ["*.pdf"], MimeTypes = ["application/pdf"] };

    public Task<string?> AskPathAsync(PrintToPdfKind kind, CancellationToken cancellationToken = default) =>
        Dispatcher.UIThread.InvokeAsync(async () =>
        {
            var window = (Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime)?.MainWindow;
            if (window is null)
                return null;
            var file = await window.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = localization.Get("Print.Pdf.Title"),
                SuggestedFileName = localization.Get(kind switch
                {
                    PrintToPdfKind.Winners => "Print.Pdf.Name.Winners",
                    PrintToPdfKind.Statement => "Print.Pdf.Name.Statement",
                    _ => "Print.Pdf.Name.SplitPrintout",
                }) + ".pdf",
                DefaultExtension = "pdf",
                FileTypeChoices = [PdfType],
            });
            return file?.TryGetLocalPath();
        });
}
