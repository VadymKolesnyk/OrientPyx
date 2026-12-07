using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// Prints split printouts and the winners list to an installed printer, laid out for a narrow thermal roll (56 or
/// 80 mm) by <see cref="ReceiptRenderer"/> / <see cref="WinnersRenderer"/>. Windows prints through GDI
/// (<see cref="GdiPrinting"/>: the driver cuts at the end of the page; a "Print to PDF" printer prompts for a file);
/// macOS and Linux through CUPS (<see cref="CupsJobs"/>: a PDF for a queue with a driver, ESC/POS raster for a thermal
/// printer added without one), plus «OrientPyx Print to PDF» (<see cref="PdfPrinter"/>) at the end of the list. Where
/// none of it exists <see cref="IsSupported"/> is false and printing throws <see cref="PrintNotSupportedException"/>.
/// </summary>
public sealed class SplitPrintService(IPrintToPdfPrompt? pdfPrompt = null) : ISplitPrintService
{
    public bool IsSupported => OperatingSystem.IsWindows() || CupsPrinting.IsAvailable || pdfPrompt is not null;

    public IReadOnlyList<string> GetInstalledPrinters() => PrinterList.Get(pdfPrompt);

    public Task PrintAsync(
        SplitPrintDocument document,
        SplitPrintLabels labels,
        PrintSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(settings);
        return PrintRollAsync(() => new ReceiptRenderer(document, labels, settings.WidthMm), settings, PrintToPdfKind.SplitPrintout, cancellationToken);
    }

    public Task PrintWinnersAsync(
        WinnersPrintDocument document,
        WinnersPrintPrintLabels labels,
        PrintSettings settings,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(labels);
        ArgumentNullException.ThrowIfNull(settings);
        return PrintRollAsync(() => new WinnersRenderer(document, labels, settings.WidthMm), settings, PrintToPdfKind.Winners, cancellationToken);
    }

    private Task PrintRollAsync(Func<IPageRenderer> createRenderer, PrintSettings settings, PrintToPdfKind kind,
        CancellationToken cancellationToken)
    {
        if (!IsSupported)
            throw new PrintNotSupportedException();

        if (!OperatingSystem.IsWindows() && pdfPrompt is not null && PdfPrinter.Is(settings.PrinterName))
            return PdfPrinter.SaveAsync(pdfPrompt, kind, () => CupsJobs.RollPdf(createRenderer(), settings.WidthMm), cancellationToken);

        // Printing is synchronous (GDI, or lp); keep it off the caller's thread so a slow spooler can't block the UI.
        return Task.Run(() =>
        {
            if (OperatingSystem.IsWindows())
                GdiPrinting.PrintRoll(createRenderer(), settings);
            else
                CupsJobs.PrintRoll(createRenderer, settings);
        }, cancellationToken);
    }
}

/// <summary>The printer list of both print services: Windows' installed printers; elsewhere the CUPS queues (default
/// first) and then «OrientPyx Print to PDF».</summary>
internal static class PrinterList
{
    public static IReadOnlyList<string> Get(IPrintToPdfPrompt? pdfPrompt)
    {
        if (OperatingSystem.IsWindows())
            return GdiPrinting.InstalledPrinters();
        var printers = CupsPrinting.IsAvailable ? CupsPrinting.GetPrinters().ToList() : [];
        if (pdfPrompt is not null)
            printers.Add(PdfPrinter.Name);
        return printers;
    }
}
