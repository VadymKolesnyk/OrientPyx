using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// Prints a participant statement («відомість») to an installed printer on A4. Renders the same
/// <see cref="ResultProtocolDocument"/> the .docx export produces (<see cref="StatementRenderer"/>) — the applied-filters
/// heading, then the flat table (Times New Roman) whose rows are already sorted by chip, own-chip cells bold, the column
/// header repeated on every page. Windows prints through GDI, macOS and Linux send a PDF to CUPS or save it through
/// «OrientPyx Print to PDF» (<see cref="PdfPrinter"/>); where none exists <see cref="IsSupported"/> is false and
/// <see cref="PrintAsync"/> throws <see cref="PrintNotSupportedException"/>.
/// </summary>
public sealed class StatementPrintService(IPrintToPdfPrompt? pdfPrompt = null) : IStatementPrintService
{
    public bool IsSupported => OperatingSystem.IsWindows() || CupsPrinting.IsAvailable || pdfPrompt is not null;

    public IReadOnlyList<string> GetInstalledPrinters() => PrinterList.Get(pdfPrompt);

    public Task PrintAsync(
        ResultProtocolDocument document,
        A4PrintSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(settings);

        if (!IsSupported)
            throw new PrintNotSupportedException();

        var landscape = document.Orientation == ProtocolOrientation.Landscape;
        if (!OperatingSystem.IsWindows() && pdfPrompt is not null && PdfPrinter.Is(settings.PrinterName))
            return PdfPrinter.SaveAsync(pdfPrompt, PrintToPdfKind.Statement,
                () => CupsJobs.A4Pdf(new StatementRenderer(document), landscape), cancellationToken);

        // Printing is synchronous (GDI, or lp); keep it off the caller's thread so a slow spooler can't block the UI.
        return Task.Run(() =>
        {
            if (OperatingSystem.IsWindows())
                GdiPrinting.PrintA4(new StatementRenderer(document), settings, landscape);
            else
                CupsJobs.PrintA4(new StatementRenderer(document), settings, landscape);
        }, cancellationToken);
    }
}
