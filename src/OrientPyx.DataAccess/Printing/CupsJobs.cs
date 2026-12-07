using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// Print jobs where there is no GDI (macOS, Linux): the shared layouts rendered by Skia and handed to CUPS. A roll job
/// goes to a raw queue (a thermal printer added without a driver) as ESC/POS raster, to any other queue as a PDF on
/// the paper its driver takes (<see cref="CupsRollPaper"/>); the A4 statement is always a PDF on A4.
/// </summary>
internal static class CupsJobs
{
    // A4 in hundredths of an inch, and the 0.5" margins of the GDI job.
    private const float A4Width = 827f;
    private const float A4Height = 1169f;
    private const float A4Margin = 50f;

    /// <param name="createRenderer">A fresh renderer per pass (a renderer keeps its page cursor).</param>
    public static void PrintRoll(Func<IPageRenderer> createRenderer, PrintSettings settings)
    {
        var printer = settings.HasPrinter ? settings.PrinterName : null;
        var width = ReceiptRenderer.RollWidth(settings.WidthMm);
        using var picture = SkiaPrinting.RecordRoll(createRenderer(), width, out var used);
        var queue = printer is null ? CupsQueue.Unknown : CupsPrinting.ReadQueue(printer);

        if (queue.IsRaw)
        {
            CupsPrinting.Submit(printer, EscPosRaster.Render(picture, width, used, settings.WidthMm), ".bin", media: null, raw: true);
            return;
        }

        var contentMm = SkiaPrinting.UnitsToMm(used + SkiaPrinting.RollBottomMarginUnits);
        var (media, pageMm) = CupsRollPaper.Choose(queue, settings.WidthMm, contentMm);
        byte[] pdf;
        if (contentMm <= pageMm + 0.5f)
        {
            pdf = SkiaPrinting.SinglePagePdf(picture, settings.WidthMm, pageMm);
        }
        else
        {
            // A fixed-length roll shorter than the printout: page it like the Windows driver's real page bottom.
            var pageUnits = SkiaPrinting.MmToUnits(pageMm);
            pdf = SkiaPrinting.PagedPdf(createRenderer(), SkiaPrinting.MmToUnits(settings.WidthMm), pageUnits,
                new PageArea(0, 0, width, pageUnits));
        }
        CupsPrinting.Submit(printer, pdf, ".pdf", media, raw: false, queue.CutOptions);
    }

    public static void PrintA4(IPageRenderer renderer, A4PrintSettings settings, bool landscape) =>
        CupsPrinting.Submit(settings.HasPrinter ? settings.PrinterName : null, A4Pdf(renderer, landscape), ".pdf", "A4", raw: false);

    /// <summary>The A4 job's PDF: pages with 0.5" margins, as GDI prints them.</summary>
    public static byte[] A4Pdf(IPageRenderer renderer, bool landscape)
    {
        var (w, h) = landscape ? (A4Height, A4Width) : (A4Width, A4Height);
        return SkiaPrinting.PagedPdf(renderer, w, h, new PageArea(A4Margin, A4Margin, w - A4Margin, h - A4Margin));
    }

    /// <summary>A roll printout as one PDF page of the roll's width and the slip's own length (+ the bottom feed) — what
    /// a driver taking custom sizes gets.</summary>
    public static byte[] RollPdf(IPageRenderer renderer, int widthMm)
    {
        using var picture = SkiaPrinting.RecordRoll(renderer, ReceiptRenderer.RollWidth(widthMm), out var used);
        var heightMm = MathF.Ceiling(SkiaPrinting.UnitsToMm(used + SkiaPrinting.RollBottomMarginUnits));
        return SkiaPrinting.SinglePagePdf(picture, widthMm, heightMm);
    }
}
