using SkiaSharp;

namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// A roll printout as ESC/POS raster for a thermal printer that has no CUPS driver (a raw queue). Almost every receipt
/// printer — Epson, Xprinter, Rongta, HPRT, the nameless 58/80 mm ones — prints <c>GS v 0</c> raster, so the slip is
/// the very picture the PDF path prints: rendered at 203 dpi across the print head (384 dots on a 58 mm roll, 576 on
/// 80 mm), thresholded to black and white, sent in bands of at most 255 rows (small printers' buffer), then a short
/// feed and a partial cut (a printer without a cutter ignores it).
/// </summary>
internal static class EscPosRaster
{
    private const int MaxBandRows = 255;
    private const byte Threshold = 160; // a little darker than mid-grey keeps anti-aliased strokes solid on paper

    /// <summary>Print-head width in dots at 203 dpi: 48 mm of a 56/58 mm roll, 72 mm of an 80 mm one.</summary>
    public static int HeadDots(int widthMm) => widthMm > 58 ? 576 : 384;

    /// <summary>Rasterizes the recorded strip (laid out <paramref name="layoutWidthUnits"/> wide) and encodes the job.</summary>
    public static byte[] Render(SKPicture picture, float layoutWidthUnits, float usedHeightUnits, int widthMm)
    {
        var dots = HeadDots(widthMm);
        var scale = dots / layoutWidthUnits;
        var height = Math.Max(1, (int)MathF.Ceiling((usedHeightUnits + SkiaPrinting.RollBottomMarginUnits / 2) * scale));
        using var bitmap = new SKBitmap(new SKImageInfo(dots, height, SKColorType.Rgba8888, SKAlphaType.Premul));
        using (var canvas = new SKCanvas(bitmap))
        {
            canvas.Clear(SKColors.White);
            canvas.Scale(scale);
            canvas.DrawPicture(picture);
        }
        return Encode(Pack(bitmap), dots / 8, height);
    }

    /// <summary>1 bit per dot, rows of <c>width / 8</c> bytes, most significant bit = leftmost dot, 1 = black.</summary>
    public static byte[] Pack(SKBitmap bitmap)
    {
        var widthBytes = (bitmap.Width + 7) / 8;
        var packed = new byte[widthBytes * bitmap.Height];
        var pixels = bitmap.GetPixelSpan();
        var bpp = bitmap.BytesPerPixel;
        var rowBytes = bitmap.RowBytes;
        for (var y = 0; y < bitmap.Height; y++)
        {
            for (var x = 0; x < bitmap.Width; x++)
            {
                var i = y * rowBytes + x * bpp;
                // Rgba8888 / Bgra8888 both keep green in the middle; luminance with the red/blue weights averaged
                // is close enough for black text on white.
                var luminance = (pixels[i] * 0.2f) + (pixels[i + 1] * 0.6f) + (pixels[i + 2] * 0.2f);
                if (luminance < Threshold)
                    packed[y * widthBytes + x / 8] |= (byte)(0x80 >> (x % 8));
            }
        }
        return packed;
    }

    /// <summary>The ESC/POS job for packed rows: init, raster bands, feed, cut.</summary>
    public static byte[] Encode(byte[] packed, int widthBytes, int height)
    {
        using var stream = new MemoryStream();
        stream.Write([0x1B, 0x40]); // ESC @ — initialize
        for (var top = 0; top < height; top += MaxBandRows)
        {
            var rows = Math.Min(MaxBandRows, height - top);
            // GS v 0 m xL xH yL yH d1…dk
            stream.Write([0x1D, 0x76, 0x30, 0x00,
                (byte)(widthBytes & 0xFF), (byte)(widthBytes >> 8),
                (byte)(rows & 0xFF), (byte)(rows >> 8)]);
            stream.Write(packed, top * widthBytes, rows * widthBytes);
        }
        stream.Write([0x1B, 0x64, 0x04]);       // ESC d 4 — feed four lines past the tear bar
        stream.Write([0x1D, 0x56, 0x42, 0x00]); // GS V 66 0 — feed to the cutter and partial cut
        return stream.ToArray();
    }
}
