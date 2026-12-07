using SkiaSharp;

namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// Renders the shared layouts with Skia: a roll printout recorded once as a picture as long as its content (then a PDF
/// page or an ESC/POS raster of exactly that length), and paged PDFs (A4, or a roll on fixed-length paper). Units are
/// the renderers' hundredths of an inch; a PDF page is in points (×0.72).
/// </summary>
internal static class SkiaPrinting
{
    private const float UnitsToPoints = 0.72f;
    private const float UnitsPerMm = 100f / 25.4f;

    /// <summary>The roll's bottom feed below the last line (≈ 4 mm), so the cut never touches the text.</summary>
    public const float RollBottomMarginUnits = 16f;

    /// <summary>Draws the whole printout as one endless strip; <paramref name="usedHeight"/> is where the content ends.</summary>
    public static SKPicture RecordRoll(IPageRenderer renderer, float widthUnits, out float usedHeight)
    {
        var page = PageArea.Endless(widthUnits);
        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(0, 0, widthUnits, page.Bottom));
        usedHeight = renderer.Render(new SkiaPrintCanvas(canvas), page).UsedBottom;
        return recorder.EndRecording();
    }

    /// <summary>One PDF page <paramref name="widthMm"/> × <paramref name="heightMm"/> holding the recorded strip.</summary>
    public static byte[] SinglePagePdf(SKPicture picture, float widthMm, float heightMm)
    {
        using var stream = new MemoryStream();
        using (var document = SKDocument.CreatePdf(stream))
        {
            var canvas = document.BeginPage(MmToPoints(widthMm), MmToPoints(heightMm));
            canvas.Scale(UnitsToPoints);
            canvas.DrawPicture(picture);
            document.EndPage();
            document.Close();
        }
        return stream.ToArray();
    }

    /// <summary>
    /// A paged PDF: page after page of <paramref name="pageWidthUnits"/> × <paramref name="pageHeightUnits"/>, the
    /// renderer drawing into <paramref name="area"/> until it has nothing more (at most 500 pages).
    /// </summary>
    public static byte[] PagedPdf(IPageRenderer renderer, float pageWidthUnits, float pageHeightUnits, PageArea area)
    {
        using var stream = new MemoryStream();
        using (var document = SKDocument.CreatePdf(stream))
        {
            for (var pageNumber = 0; pageNumber < 500; pageNumber++)
            {
                var canvas = document.BeginPage(pageWidthUnits * UnitsToPoints, pageHeightUnits * UnitsToPoints);
                canvas.Scale(UnitsToPoints);
                var result = renderer.Render(new SkiaPrintCanvas(canvas), area);
                document.EndPage();
                if (!result.HasMore)
                    break;
            }
            document.Close();
        }
        return stream.ToArray();
    }

    public static float UnitsToMm(float units) => units / UnitsPerMm;

    public static float MmToUnits(float mm) => mm * UnitsPerMm;

    private static float MmToPoints(float mm) => mm / 25.4f * 72f;
}
