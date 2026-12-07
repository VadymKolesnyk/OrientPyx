using System.Collections.Concurrent;
using System.Text;
using SkiaSharp;

namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// <see cref="IPrintCanvas"/> over a Skia canvas whose unit is a hundredth of an inch (the caller scales it: 0.72 for a
/// PDF page in points, dots-per-inch / 100 for a raster). Used where GDI is not available (macOS, Linux) for the PDF
/// sent to CUPS and the ESC/POS raster. It mimics GDI's text placement: a line is drawn from its top, and
/// <see cref="MeasureWidth"/> / <see cref="DrawText"/> keep GDI+'s 1/6 em side padding so the layouts' insets still
/// hold. A character the chosen family lacks is drawn in a system fallback font instead of a box.
/// </summary>
internal sealed class SkiaPrintCanvas(SKCanvas canvas) : IPrintCanvas
{
    private const float PointsToUnits = 100f / 72f;

    // First installed family wins: Windows, macOS, Linux, then anything.
    private static readonly string[] MonoFamilies = ["Consolas", "Menlo", "DejaVu Sans Mono", "Liberation Mono", "Courier New"];
    private static readonly string[] SerifFamilies = ["Times New Roman", "Liberation Serif", "DejaVu Serif", "Times"];

    private static readonly ConcurrentDictionary<(PrintTypeface, bool), SKTypeface> Typefaces = new();

    public IPrintFont CreateFont(PrintTypeface typeface, float sizePt, bool bold = false) =>
        new SkiaFont(Typefaces.GetOrAdd((typeface, bold), key => Resolve(key.Item1, key.Item2)), sizePt);

    public float LineHeight(IPrintFont font) => F(font).Primary.Spacing;

    public float MeasureWidth(string text, IPrintFont font) => MeasureTypographic(text, font) + F(font).Em / 3f;

    public float MeasureTypographic(string text, IPrintFont font)
    {
        var f = F(font);
        float width = 0;
        foreach (var (run, skFont) in f.Runs(text))
            width += skFont.MeasureText(run);
        return width;
    }

    public void DrawText(string text, IPrintFont font, float x, float y) => DrawRuns(text, F(font), x + F(font).Em / 6f, y);

    public void DrawTypographic(string text, IPrintFont font, float x, float y) => DrawRuns(text, F(font), x, y);

    public void DrawCentred(string text, IPrintFont font, float centreX, float y) =>
        DrawRuns(text, F(font), centreX - MeasureTypographic(text, font) / 2f, y);

    public void DrawCell(string text, IPrintFont font, float x, float y, float width, float height, bool centre)
    {
        text ??= string.Empty;
        var shown = Fit(text, font, width);
        var w = MeasureTypographic(shown, font);
        var left = centre ? x + (width - w) / 2f : x + F(font).Em / 6f;
        var top = y + (height - LineHeight(font)) / 2f;
        DrawRuns(shown, F(font), left, top);
    }

    public void DrawRect(float x, float y, float width, float height, float penWidth, byte gray = 0)
    {
        using var paint = Stroke(penWidth, gray);
        canvas.DrawRect(x, y, width, height, paint);
    }

    public void DrawLine(float x1, float y1, float x2, float y2, float penWidth, byte gray = 0)
    {
        using var paint = Stroke(penWidth, gray);
        canvas.DrawLine(x1, y1, x2, y2, paint);
    }

    public PrintFontMetrics Metrics(IPrintFont font)
    {
        var f = F(font).Primary;
        return new PrintFontMetrics(f.Spacing, f.Size, -f.Metrics.Ascent);
    }

    // The longest prefix of text that fits the width with a trailing «…» (GDI's EllipsisCharacter trimming).
    private string Fit(string text, IPrintFont font, float width)
    {
        if (MeasureTypographic(text, font) <= width)
            return text;
        for (var length = text.Length - 1; length > 0; length--)
        {
            var candidate = text[..length].TrimEnd() + "…";
            if (MeasureTypographic(candidate, font) <= width)
                return candidate;
        }
        return string.Empty;
    }

    private void DrawRuns(string text, SkiaFont font, float x, float y)
    {
        if (string.IsNullOrEmpty(text))
            return;
        using var paint = new SKPaint { Color = SKColors.Black, IsAntialias = true };
        var baseline = y - font.Primary.Metrics.Ascent;
        foreach (var (run, skFont) in font.Runs(text))
        {
            canvas.DrawText(run, x, baseline, skFont, paint);
            x += skFont.MeasureText(run);
        }
    }

    private static SKPaint Stroke(float width, byte gray) => new()
    {
        Color = new SKColor(gray, gray, gray),
        IsStroke = true,
        StrokeWidth = width,
        IsAntialias = true
    };

    private static SKTypeface Resolve(PrintTypeface typeface, bool bold)
    {
        var style = bold ? SKFontStyle.Bold : SKFontStyle.Normal;
        foreach (var family in typeface == PrintTypeface.Mono ? MonoFamilies : SerifFamilies)
        {
            var match = SKFontManager.Default.MatchFamily(family, style);
            if (match is not null)
                return match;
        }
        return SKTypeface.FromFamilyName(typeface == PrintTypeface.Mono ? "monospace" : "serif", style) ?? SKTypeface.Default;
    }

    private static SkiaFont F(IPrintFont font) => (SkiaFont)font;

    private sealed class SkiaFont : IPrintFont
    {
        private readonly Dictionary<SKTypeface, SKFont> _fallbacks = [];

        public SkiaFont(SKTypeface typeface, float sizePt)
        {
            SizePt = sizePt;
            Primary = NewFont(typeface);
        }

        public float SizePt { get; }
        public SKFont Primary { get; }
        public float Em => Primary.Size;

        // Splits text into runs drawable by one font: the primary where it has the glyph, a matched fallback elsewhere.
        public IEnumerable<(string Run, SKFont Font)> Runs(string text)
        {
            var run = new StringBuilder();
            SKFont? current = null;
            foreach (var rune in text.EnumerateRunes())
            {
                var font = FontFor(rune);
                if (current is not null && font != current)
                {
                    yield return (run.ToString(), current);
                    run.Clear();
                }
                current = font;
                run.Append(rune.ToString());
            }
            if (current is not null && run.Length > 0)
                yield return (run.ToString(), current);
        }

        private SKFont FontFor(Rune rune)
        {
            if (Rune.IsWhiteSpace(rune) || Primary.Typeface.GetGlyph(rune.Value) != 0)
                return Primary;
            var typeface = SKFontManager.Default.MatchCharacter(Primary.Typeface.FamilyName, Primary.Typeface.FontStyle, null, rune.Value);
            if (typeface is null)
                return Primary;
            if (!_fallbacks.TryGetValue(typeface, out var font))
                _fallbacks[typeface] = font = NewFont(typeface);
            return font;
        }

        private SKFont NewFont(SKTypeface typeface) =>
            new(typeface, SizePt * PointsToUnits) { Subpixel = true, Edging = SKFontEdging.Antialias };

        public void Dispose()
        {
            Primary.Dispose();
            foreach (var font in _fallbacks.Values)
                font.Dispose();
        }
    }
}
