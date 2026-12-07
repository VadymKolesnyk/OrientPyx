namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// The surface the print renderers draw on, so one layout serves every printing back-end: GDI on Windows
/// (<see cref="GdiPrintCanvas"/>) and Skia → PDF / ESC/POS raster elsewhere (<see cref="SkiaPrintCanvas"/>). Units are
/// hundredths of an inch (the GDI printer page unit the layouts were written in); font sizes are points. The members are
/// exactly what the renderers use, with GDI's semantics: a line's top-left at (x, y), <see cref="MeasureWidth"/> with
/// GDI+'s side padding, <see cref="MeasureTypographic"/> / <see cref="DrawTypographic"/> without it.
/// </summary>
internal interface IPrintCanvas
{
    IPrintFont CreateFont(PrintTypeface typeface, float sizePt, bool bold = false);

    /// <summary>The font's line spacing (GDI <c>Font.GetHeight(Graphics)</c>).</summary>
    float LineHeight(IPrintFont font);

    /// <summary>The width GDI+ <c>MeasureString</c> reports with its default format (glyphs plus side padding).</summary>
    float MeasureWidth(string text, IPrintFont font);

    /// <summary>The width of the glyphs alone (GDI+ <c>StringFormat.GenericTypographic</c>).</summary>
    float MeasureTypographic(string text, IPrintFont font);

    /// <summary>Text with its line box's top-left at (x, y), default format.</summary>
    void DrawText(string text, IPrintFont font, float x, float y);

    /// <summary>Text with no side padding (GDI+ <c>GenericTypographic</c>), top-left at (x, y).</summary>
    void DrawTypographic(string text, IPrintFont font, float x, float y);

    /// <summary>Text centred horizontally on <paramref name="centreX"/>, line top at y.</summary>
    void DrawCentred(string text, IPrintFont font, float centreX, float y);

    /// <summary>One line in a cell: left or centred, centred vertically, cut with «…» when too wide, never wrapped.</summary>
    void DrawCell(string text, IPrintFont font, float x, float y, float width, float height, bool centre);

    /// <summary>A rectangle outline; <paramref name="gray"/> 0 = black, 255 = white.</summary>
    void DrawRect(float x, float y, float width, float height, float penWidth, byte gray = 0);

    void DrawLine(float x1, float y1, float x2, float y2, float penWidth, byte gray = 0);

    /// <summary>The metrics the missed-control frames are placed by (same formulas as GDI's font family metrics).</summary>
    PrintFontMetrics Metrics(IPrintFont font);
}

/// <summary>A font made by <see cref="IPrintCanvas.CreateFont"/>; dispose it after the page.</summary>
internal interface IPrintFont : IDisposable
{
    float SizePt { get; }
}

/// <summary>The two families the printouts use: a monospace one (receipts) and a serif one (A4 statement).</summary>
internal enum PrintTypeface
{
    Mono,
    Serif
}

/// <param name="LineHeight">Line spacing (as <see cref="IPrintCanvas.LineHeight"/>).</param>
/// <param name="Em">The em height.</param>
/// <param name="Ascent">Distance from the line top to the baseline.</param>
internal readonly record struct PrintFontMetrics(float LineHeight, float Em, float Ascent);

/// <summary>The printable box of one page, in hundredths of an inch.</summary>
internal readonly record struct PageArea(float Left, float Top, float Right, float Bottom)
{
    /// <summary>A page with no bottom: a roll printed as one strip as long as its content.</summary>
    public static PageArea Endless(float width) => new(0, 0, width, 1_000_000f);
}

/// <param name="HasMore">Another page follows (the content did not fit).</param>
/// <param name="UsedBottom">The y just below the last thing drawn.</param>
internal readonly record struct PageResult(bool HasMore, float UsedBottom);

/// <summary>A layout that draws page after page, keeping its cursor between calls.</summary>
internal interface IPageRenderer
{
    PageResult Render(IPrintCanvas canvas, PageArea page);
}
