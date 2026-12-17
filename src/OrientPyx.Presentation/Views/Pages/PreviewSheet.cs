using Avalonia;

namespace OrientPyx.Presentation.Views.Pages;

/// <summary>
/// The protocol previews' sheet in the .docx's own measures. The page is drawn 720 px on its short side
/// (LandscapeToPageWidthConverter), so a point is 720 / 595.3 px (A4 = 11906 twips = 595.3 pt wide); the writers' page
/// margins (720 twips), footer distance (360 twips), fonts, cell margins and column-width rules scaled by it make a
/// preview page hold the rows a Word page holds. The Views bind the sheet's padding and the header's font sizes here.
/// </summary>
public static class PreviewSheet
{
    public const double ShortSide = 720;
    public const double A4Ratio = 297.0 / 210.0;
    public const double PxPerPt = ShortSide / 595.3;

    /// <summary>The white sheet Border's BorderThickness in the Views.</summary>
    public const double Border = 1;

    /// <summary>Word's single line spacing of Times New Roman, as a multiple of the font size.</summary>
    public const double LineFactor = 1.15;

    public static double Pt(double points) => points * PxPerPt;

    public static double Twips(double twips) => twips / 20 * PxPerPt;

    /// <summary>One single-spaced line of text of that size (an empty paragraph between two tables).</summary>
    public static double Line(double points) => Pt(points) * LineFactor;

    /// <summary>A TextBlock's LineHeight for a font of <paramref name="fontPx"/> pixels: Word's single spacing (Avalonia's
    /// own line of Times New Roman is ≈ 1.2 × the size — a page would hold fewer rows than the .docx).</summary>
    public static double LineHeightFor(double fontPx) => fontPx * LineFactor;

    /// <summary>The page margin on every side (720 twips).</summary>
    public static double Margin { get; } = Twips(720);

    /// <summary>The footer's distance from the page's bottom edge (360 twips), inside the bottom margin.</summary>
    public static double FooterDistance { get; } = Twips(360);

    /// <summary>The sheet's padding: the page margins. The bottom one is drawn by <see cref="PreviewPager"/> — with
    /// the footer in it.</summary>
    public static Thickness Padding { get; } = new(Twips(720), Twips(720), Twips(720), 0);

    /// <summary>The header's lines as the writers print them: organisation and competition 12 pt, the title 14 pt,
    /// the date / type / venue line 11 pt.</summary>
    public static double SubtitleFontSize { get; } = Pt(12);

    public static double TitleFontSize { get; } = Pt(14);

    public static double LineFontSize { get; } = Pt(11);

    /// <summary>The summary protocol's date / type / venue line: its writer's table font, 10 pt.</summary>
    public static double SummaryLineFontSize { get; } = Pt(10);

    /// <summary>Above the first table: the empty paragraph the writers put under the header (11 pt; 10 pt in the summary
    /// protocol).</summary>
    public static Thickness TableMargin { get; } = new(0, Line(11), 0, 0);

    public static Thickness SummaryTableMargin { get; } = new(0, Line(10), 0, 0);

    public static double PageWidth(bool landscape) => landscape ? ShortSide * A4Ratio : ShortSide;

    public static double PageHeight(bool landscape) => landscape ? ShortSide : ShortSide * A4Ratio;

    /// <summary>The printable width (inside the margins).</summary>
    public static double ContentWidth(bool landscape) => PageWidth(landscape) - 2 * Margin;

    /// <summary>The printable height (inside the margins).</summary>
    public static double ContentHeight(bool landscape) => PageHeight(landscape) - 2 * Margin;
}
