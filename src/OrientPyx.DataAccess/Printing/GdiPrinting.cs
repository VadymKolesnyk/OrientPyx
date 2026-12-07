using System.Runtime.Versioning;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// The Windows printing back-end: a GDI+ <c>PrintDocument</c> per job, its pages drawn by the shared renderers through
/// <see cref="GdiPrintCanvas"/>. Behaviour is the one the app shipped with (roll paper choice, true paper coordinates,
/// the driver's real printable bottom).
/// </summary>
[SupportedOSPlatform("windows")]
internal static class GdiPrinting
{
    public static IReadOnlyList<string> InstalledPrinters()
    {
        var names = new List<string>();
        foreach (var name in System.Drawing.Printing.PrinterSettings.InstalledPrinters)
            if (name is string s)
                names.Add(s);
        return names;
    }

    /// <summary>A thermal-roll job (split slip, winners): the driver's longest roll paper, no margins.</summary>
    public static void PrintRoll(IPageRenderer renderer, PrintSettings settings)
    {
        using var doc = new System.Drawing.Printing.PrintDocument();
        if (settings.HasPrinter)
            doc.PrinterSettings.PrinterName = settings.PrinterName;

        // A tall page lets the whole receipt flow as one continuous strip; the driver cuts at the printed end.
        doc.DefaultPageSettings.PaperSize = RollPaper.Choose(doc.PrinterSettings, settings.WidthMm);
        doc.DefaultPageSettings.Margins = new System.Drawing.Printing.Margins(0, 0, 0, 0);

        // Draw in true paper coordinates: (0,0) is the physical paper corner, not the inside of the printer's
        // (often large, asymmetric) non-printable margin. With OriginAtMargins=true the driver shifted the
        // whole slip right by its hard left margin, leaving the big empty band on the left of the receipt.
        // We compensate for the real unprintable edge ourselves with a small fixed inset in the renderer.
        doc.OriginAtMargins = false;

        doc.PrintPage += (_, e) =>
        {
            var page = new PageArea(0, 0, e.PageBounds.Width, PrintPageArea.Bottom(e));
            e.HasMorePages = renderer.Render(new GdiPrintCanvas(e.Graphics!), page).HasMore;
        };
        doc.Print();
    }

    /// <summary>An A4 job (the statement), 0.5″ margins, portrait or landscape.</summary>
    public static void PrintA4(IPageRenderer renderer, A4PrintSettings settings, bool landscape)
    {
        using var doc = new System.Drawing.Printing.PrintDocument();
        if (settings.HasPrinter)
            doc.PrinterSettings.PrinterName = settings.PrinterName;

        doc.DefaultPageSettings.PaperSize =
            new System.Drawing.Printing.PaperSize("A4", 827, 1169); // A4 in hundredths of an inch (210×297 mm)
        doc.DefaultPageSettings.Landscape = landscape;
        doc.DefaultPageSettings.Margins = new System.Drawing.Printing.Margins(50, 50, 50, 50); // 0.5" all round

        doc.PrintPage += (_, e) =>
        {
            var m = e.MarginBounds;
            e.HasMorePages = renderer.Render(new GdiPrintCanvas(e.Graphics!), new PageArea(m.Left, m.Top, m.Right, m.Bottom)).HasMore;
        };
        doc.Print();
    }
}

/// <summary>
/// The paper a receipt is printed on. Roll-printer drivers ignore a made-up custom size and fall back to their
/// default — on XP-80C / GP-U80 that is 297 mm, so a long winners list came out cut into 297 mm pieces. Instead they
/// list their own roll sizes, the longest being «80(72.1) x 3276 mm» (XP-80C, GP-U80, POS-58), and feed only up to
/// the last drawn line: the spooled job for a short slip is byte-identical on 297 mm and 3276 mm paper (2026-11-08).
/// So the driver's longest roll paper is taken — narrow (≤ ~90 mm) and at least three times taller than wide, which no
/// sheet, envelope or card is, so an office printer is never sent a "roll". The roll width closest to the chosen one
/// wins a tie (EPSON lists 58 and 80 mm rolls). A printer with no roll paper (A4 laser, PDF) gets the custom size and
/// the renderers page it by its real height (<see cref="PrintPageArea"/>).
/// </summary>
[SupportedOSPlatform("windows")]
internal static class RollPaper
{
    // Hundredths of an inch (the printer's unit): 56 mm ≈ 215, 80 mm ≈ 302, the widest roll ≈ 90 mm.
    private const int MaxRollWidth = 354;

    public static System.Drawing.Printing.PaperSize Choose(System.Drawing.Printing.PrinterSettings printer, int widthMm)
    {
        var wanted = widthMm <= 56 ? 215 : 302;
        System.Drawing.Printing.PaperSize? best = null;
        try
        {
            foreach (System.Drawing.Printing.PaperSize p in printer.PaperSizes)
            {
                if (p.Width <= 0 || p.Width > MaxRollWidth || p.Height < 3 * p.Width)
                    continue;
                if (best is null
                    || p.Height > best.Height
                    || (p.Height == best.Height && Math.Abs(p.Width - wanted) < Math.Abs(best.Width - wanted)))
                    best = p;
            }
        }
        catch (Exception ex) when (ex is System.Drawing.Printing.InvalidPrinterException or System.ComponentModel.Win32Exception)
        {
            // Unknown/offline printer: keep the custom size; Print() reports the real problem.
        }

        return best ?? new System.Drawing.Printing.PaperSize("Receipt", wanted, 3276);
    }
}

/// <summary>
/// The page the printer driver really prints. <see cref="System.Drawing.Printing.PrintPageEventArgs.PageBounds"/> only
/// echoes the paper size we asked for (the ~83 cm roll), but many drivers silently cap it — XP-80C, EPSON TM-T88 and
/// GP-U80 at 297 mm, Microsoft Print to PDF at A4 — and whatever is drawn below the real page is dropped without an
/// error (a long winners list lost every group past the first 297 mm, 2026-11-08). The Graphics' visible clip is the
/// driver's actual printable area in the same 1/100" units, so the usable bottom is the smaller of the two.
/// </summary>
[SupportedOSPlatform("windows")]
internal static class PrintPageArea
{
    public static float Bottom(System.Drawing.Printing.PrintPageEventArgs e)
    {
        float requested = e.PageBounds.Height;
        var clip = e.Graphics!.VisibleClipBounds;
        return clip.Height > 0 && float.IsFinite(clip.Bottom) ? Math.Min(requested, clip.Bottom) : requested;
    }
}
