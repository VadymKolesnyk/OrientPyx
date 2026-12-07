using System.Drawing;
using System.Runtime.Versioning;

namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// <see cref="IPrintCanvas"/> over a GDI+ <see cref="Graphics"/> of a <c>PrintDocument</c> page — the very calls the
/// renderers made before they were split from GDI, so Windows prints exactly as it did (Consolas / Times New Roman).
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class GdiPrintCanvas(Graphics g) : IPrintCanvas
{
    public IPrintFont CreateFont(PrintTypeface typeface, float sizePt, bool bold = false) =>
        new GdiFont(new Font(typeface == PrintTypeface.Mono ? "Consolas" : "Times New Roman", sizePt,
            bold ? FontStyle.Bold : FontStyle.Regular));

    public float LineHeight(IPrintFont font) => F(font).GetHeight(g);

    public float MeasureWidth(string text, IPrintFont font) => g.MeasureString(text, F(font)).Width;

    public float MeasureTypographic(string text, IPrintFont font)
    {
        using var format = new StringFormat(StringFormat.GenericTypographic);
        return g.MeasureString(text, F(font), int.MaxValue, format).Width;
    }

    public void DrawText(string text, IPrintFont font, float x, float y) => g.DrawString(text, F(font), Brushes.Black, x, y);

    public void DrawTypographic(string text, IPrintFont font, float x, float y)
    {
        using var format = new StringFormat(StringFormat.GenericTypographic);
        g.DrawString(text, F(font), Brushes.Black, x, y, format);
    }

    public void DrawCentred(string text, IPrintFont font, float centreX, float y)
    {
        using var format = new StringFormat { Alignment = StringAlignment.Center };
        g.DrawString(text, F(font), Brushes.Black, centreX, y, format);
    }

    public void DrawCell(string text, IPrintFont font, float x, float y, float width, float height, bool centre)
    {
        using var format = new StringFormat
        {
            Alignment = centre ? StringAlignment.Center : StringAlignment.Near,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = StringFormatFlags.NoWrap
        };
        g.DrawString(text ?? string.Empty, F(font), Brushes.Black, new RectangleF(x, y, width, height), format);
    }

    public void DrawRect(float x, float y, float width, float height, float penWidth, byte gray = 0)
    {
        using var pen = new Pen(Color.FromArgb(gray, gray, gray), penWidth);
        g.DrawRectangle(pen, x, y, width, height);
    }

    public void DrawLine(float x1, float y1, float x2, float y2, float penWidth, byte gray = 0)
    {
        using var pen = new Pen(Color.FromArgb(gray, gray, gray), penWidth);
        g.DrawLine(pen, x1, y1, x2, y2);
    }

    public PrintFontMetrics Metrics(IPrintFont font)
    {
        var f = F(font);
        var family = f.FontFamily;
        var lineSpacing = (float)family.GetLineSpacing(f.Style);
        var textHeight = f.GetHeight(g);
        return new PrintFontMetrics(
            textHeight,
            textHeight * family.GetEmHeight(f.Style) / lineSpacing,
            textHeight * family.GetCellAscent(f.Style) / lineSpacing);
    }

    private static Font F(IPrintFont font) => ((GdiFont)font).Font;

    private sealed class GdiFont(Font font) : IPrintFont
    {
        public Font Font { get; } = font;
        public float SizePt => Font.Size;
        public void Dispose() => Font.Dispose();
    }
}
