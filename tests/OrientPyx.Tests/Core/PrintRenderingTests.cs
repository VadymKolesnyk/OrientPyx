using System.Text;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.DataAccess.Printing;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using SkiaSharp;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The printing path used where there is no GDI (macOS, Linux): the shared layouts drawn by Skia into the PDF sent to
/// CUPS and the ESC/POS raster for a driverless thermal printer, plus the parsing of the CUPS tools' answers. Runs on
/// every OS (no printer needed). Set ORIENTPYX_PRINT_DUMP to a folder to get the PDFs / raster PNGs for a look.
/// </summary>
public sealed class PrintRenderingTests
{
    private static readonly SplitPrintLabels Labels = SplitPrintLabelsFactory.Create(new JsonLocalizationService());

    [Theory]
    [InlineData(56)]
    [InlineData(80)]
    public void Receipt_RendersAsOneStripInsideTheRoll(int widthMm)
    {
        var width = ReceiptRenderer.RollWidth(widthMm);
        using var picture = SkiaPrinting.RecordRoll(new ReceiptRenderer(SplitPrintSample.Create(), Labels, widthMm), width, out var used);

        Assert.InRange(used, 100f, 2000f);
        Assert.True(picture.CullRect.Width <= width + 0.5f);
        var pdf = SkiaPrinting.SinglePagePdf(picture, widthMm, SkiaPrinting.UnitsToMm(used + SkiaPrinting.RollBottomMarginUnits));
        AssertPdf(pdf, pages: 1);
        Dump($"receipt-{widthMm}.pdf", pdf);
    }

    [Theory]
    [InlineData(56)]
    [InlineData(80)]
    public void Receipt_EveryTableLineFitsTheRoll(int widthMm)
    {
        // The widest fixed-width line at the chosen font size stays inside the band the renderer lays out in.
        var width = ReceiptRenderer.RollWidth(widthMm);
        var probe = new MeasuringCanvas();
        new ReceiptRenderer(Mispunched(), Labels, widthMm).Render(probe, PageArea.Endless(width));

        Assert.NotEmpty(probe.Lines);
        Assert.All(probe.Lines, l => Assert.True(l.Right <= width - 8f + 0.5f, $"«{l.Text}» ends at {l.Right:0.0} > {width - 8f}"));
        Assert.True(probe.Frames > 0, "the missed controls of the correct order are framed");
    }

    [Fact]
    public void Receipt_PagesOntoAShortRoll()
    {
        var renderer = new ReceiptRenderer(SplitPrintSample.Create(), Labels, 80);
        var first = renderer.Render(new SkiaPrintCanvas(new SKCanvas(new SKBitmap(10, 10))), new PageArea(0, 0, 302, 150));
        Assert.True(first.HasMore);
        var pdf = SkiaPrinting.PagedPdf(new ReceiptRenderer(SplitPrintSample.Create(), Labels, 80), 315, 150, new PageArea(0, 0, 302, 150));
        Assert.True(CountPages(pdf) >= 2);
    }

    [Fact]
    public void Winners_RenderAllGroups()
    {
        var doc = new WinnersPrintDocument
        {
            CompetitionName = "Кубок Карпат",
            Title = "Протокол результатів",
            DateText = "День 1 — 30.05.2026",
            Groups = Enumerable.Range(1, 12).Select(g => new WinnersGroupSection($"Ч{g}0",
            [
                new WinnersPlace(1, "1 місце", [new WinnerEntry("Іваненко Петро", "0:31:12")]),
                new WinnersPlace(2, "2 місце", [new WinnerEntry("Петренко Іван", "0:32:40")]),
                new WinnersPlace(3, "2 третіх місця", [new WinnerEntry("Коваль Олена", "0:35:01"), new WinnerEntry("Шевчук Анна", "0:35:01")])
            ])).ToList()
        };
        var labels = new WinnersPrintPrintLabels("ПРИЗЕРИ");
        using var picture = SkiaPrinting.RecordRoll(new WinnersRenderer(doc, labels, 80), 302, out var used);
        Assert.True(used > 1000, "twelve groups make a long strip");
        Dump("winners-80.pdf", SkiaPrinting.SinglePagePdf(picture, 80, SkiaPrinting.UnitsToMm(used + 16)));
    }

    [Theory]
    [InlineData(ProtocolOrientation.Portrait)]
    [InlineData(ProtocolOrientation.Landscape)]
    public void Statement_FlowsOntoSeveralA4Pages(ProtocolOrientation orientation)
    {
        var doc = new ResultProtocolDocument
        {
            Orientation = orientation,
            FilterSummary = "Відомість: день 1, усі групи",
            ColumnHeaders = ["№", "Прізвище, ім'я", "Група", "Чіп", "Клуб"],
            Sections =
            [
                new ResultProtocolSection
                {
                    Rows = Enumerable.Range(1, 150).Select(i => new ResultProtocolBodyRow(
                        [i.ToString(), $"Учасник Дуже-Довге-Прізвище {i}", "Ж21", (8000000 + i).ToString(), "СК «Азимут» Київ"],
                        BoldCells: [false, false, false, i % 3 == 0, false])).ToList()
                }
            ]
        };
        var landscape = orientation == ProtocolOrientation.Landscape;
        var (w, h) = landscape ? (1169f, 827f) : (827f, 1169f);
        var pdf = SkiaPrinting.PagedPdf(new StatementRenderer(doc), w, h, new PageArea(50, 50, w - 50, h - 50));
        Assert.True(CountPages(pdf) >= 3);
        Dump($"statement-{orientation}.pdf", pdf);
    }

    [Theory]
    [InlineData(56, 384)]
    [InlineData(80, 576)]
    public void EscPos_RasterIsBandedAcrossTheHead(int widthMm, int dots)
    {
        var width = ReceiptRenderer.RollWidth(widthMm);
        using var picture = SkiaPrinting.RecordRoll(new ReceiptRenderer(Mispunched(), Labels, widthMm), width, out var used);
        var job = EscPosRaster.Render(picture, width, used, widthMm);

        Assert.Equal([0x1B, 0x40], job[..2]);
        Assert.Equal([0x1D, 0x56, 0x42, 0x00], job[^4..]);
        var bands = ParseBands(job, out var height);
        Assert.All(bands, b => Assert.Equal(dots / 8, b.WidthBytes));
        Assert.All(bands, b => Assert.InRange(b.Rows, 1, 255));
        Assert.True(bands.Count >= 2, "a slip is taller than one 255-row band");
        Assert.True(bands.Sum(b => b.Black) > 1000, "the text comes out black");
        DumpRaster($"escpos-{widthMm}.png", job, dots, height);
    }

    [Fact]
    public void EscPos_EncodesRowsMsbFirst()
    {
        var packed = new byte[] { 0x80, 0x01 };
        var job = EscPosRaster.Encode(packed, 1, 2);
        Assert.Equal(new byte[] { 0x1B, 0x40, 0x1D, 0x76, 0x30, 0x00, 1, 0, 2, 0, 0x80, 0x01, 0x1B, 0x64, 0x04, 0x1D, 0x56, 0x42, 0x00 }, job);
    }

    [Fact]
    public void Lp_ArgumentsForDocumentAndRawJobs()
    {
        Assert.Equal(["-d", "XP-80C", "-t", "OrientPyx", "-o", "media=Custom.80x120mm", "-o", "print-scaling=none", "--", "/tmp/a.pdf"],
            CupsPrinting.BuildLpArguments("XP-80C", "/tmp/a.pdf", "Custom.80x120mm", raw: false));
        Assert.Equal(["-d", "Thermal", "-t", "OrientPyx", "-o", "raw", "--", "/tmp/a.bin"],
            CupsPrinting.BuildLpArguments("Thermal", "/tmp/a.bin", null, raw: true));
        Assert.Equal(["-t", "OrientPyx", "-o", "media=A4", "-o", "print-scaling=none", "--", "/tmp/s.pdf"],
            CupsPrinting.BuildLpArguments(null, "/tmp/s.pdf", "A4", raw: false));
    }

    [Fact]
    public void Lpstat_DefaultPrinterComesFirst()
    {
        Assert.Equal("Office", CupsPrinting.ParseDefault("system default destination: Office\n"));
        Assert.Null(CupsPrinting.ParseDefault("no system default destination\n"));
        Assert.Equal(["Office", "Thermal", "PDF"], CupsPrinting.OrderPrinters("Thermal\nOffice\nPDF\n", "Office"));
        Assert.Empty(CupsPrinting.OrderPrinters("", null));
    }

    [Fact]
    public void Queue_RawWithoutOptions_CustomOrRollPaperOtherwise()
    {
        Assert.True(CupsQueue.Parse("", null).IsRaw);

        var custom = CupsQueue.Parse("PageSize/Media Size: *X80MMY297MM Custom.WIDTHxHEIGHT\nCutMedia/Cut: *0 1\n", null);
        Assert.False(custom.IsRaw);
        Assert.True(custom.AcceptsCustomSize);
        Assert.Equal(("Custom.80x123mm", 123f), CupsRollPaper.Choose(custom, 80, 122.2f));

        const string ppd = """
            *PaperDimension X80MMY297MM/80 x 297 mm: "226.8 841.9"
            *PaperDimension X80MMY3276MM/80 x 3276 mm: "226.8 9286.3"
            *PaperDimension X58MMY3276MM/58 x 3276 mm: "164.4 9286.3"
            *PaperDimension A4/A4: "595 842"
            """;
        var rolls = CupsQueue.Parse("PageSize/Media Size: *X80MMY297MM X80MMY3276MM X58MMY3276MM A4\n", ppd);
        Assert.False(rolls.AcceptsCustomSize);
        Assert.Equal(4, rolls.Papers.Count);
        var (media, page) = CupsRollPaper.Choose(rolls, 80, 150);
        Assert.Equal("X80MMY3276MM", media);
        Assert.InRange(page, 3275, 3277);
        Assert.Equal("X58MMY3276MM", CupsRollPaper.Choose(rolls, 56, 150).Media);

        var named = CupsQueue.Parse("PageSize/Media Size: *80x297mm 80x3276mm\n", null);
        Assert.Equal("80x3276mm", CupsRollPaper.Choose(named, 80, 100).Media);

        var office = CupsQueue.Parse("PageSize/Media Size: Letter *A4\n", "*PaperDimension A4/A4: \"595 842\"\n*PaperDimension Letter/Letter: \"612 792\"\n");
        Assert.Equal((null, 100f), CupsRollPaper.Choose(office, 80, 99.5f));
    }

    private static SplitPrintDocument Mispunched()
    {
        var sample = SplitPrintSample.Create();
        return new SplitPrintDocument
        {
            FullName = sample.FullName,
            GroupName = sample.GroupName,
            Number = "157",
            ChipNumber = sample.ChipNumber,
            IsRentalChip = true,
            StartClock = sample.StartClock,
            FinishClock = sample.FinishClock,
            ResultText = sample.ResultText,
            StatusText = "MP",
            StatusDetail = "33, 35",
            TotalDistanceText = sample.TotalDistanceText,
            AvgPaceText = sample.AvgPaceText,
            Rows = sample.Rows,
            CorrectOrder = new[] { "31", "32", "33", "34", "35", "36", "37", "100" }.Select(c => new SplitPrintCorrectRow(c, c is not ("33" or "35"))).ToList()
        };
    }

    private static void AssertPdf(byte[] pdf, int pages)
    {
        Assert.Equal("%PDF", Encoding.ASCII.GetString(pdf, 0, 4));
        Assert.Equal(pages, CountPages(pdf));
    }

    private static int CountPages(byte[] pdf)
    {
        var text = Encoding.Latin1.GetString(pdf);
        var count = 0;
        for (var i = text.IndexOf("/Type /Page", StringComparison.Ordinal); i >= 0; i = text.IndexOf("/Type /Page", i + 1, StringComparison.Ordinal))
            if (i + 11 >= text.Length || text[i + 11] != 's')
                count++;
        return count;
    }

    private sealed record Band(int WidthBytes, int Rows, int Black, int Offset);

    private static List<Band> ParseBands(byte[] job, out int height)
    {
        var bands = new List<Band>();
        height = 0;
        for (var i = 2; i + 8 <= job.Length && job[i] == 0x1D && job[i + 1] == 0x76;)
        {
            var w = job[i + 4] | (job[i + 5] << 8);
            var rows = job[i + 6] | (job[i + 7] << 8);
            var data = job.AsSpan(i + 8, w * rows);
            var black = 0;
            foreach (var b in data)
                black += System.Numerics.BitOperations.PopCount(b);
            bands.Add(new Band(w, rows, black, i + 8));
            height += rows;
            i += 8 + w * rows;
        }
        return bands;
    }

    private static string? DumpFolder => Environment.GetEnvironmentVariable("ORIENTPYX_PRINT_DUMP") is { Length: > 0 } d ? d : null;

    private static void Dump(string name, byte[] content)
    {
        if (DumpFolder is { } folder)
        {
            Directory.CreateDirectory(folder);
            File.WriteAllBytes(Path.Combine(folder, name), content);
        }
    }

    // Decodes the ESC/POS bands back into a picture of what the printer would put on paper.
    private static void DumpRaster(string name, byte[] job, int dots, int height)
    {
        if (DumpFolder is null)
            return;
        using var bitmap = new SKBitmap(dots, height);
        var y = 0;
        foreach (var band in ParseBands(job, out _))
        {
            for (var r = 0; r < band.Rows; r++, y++)
                for (var x = 0; x < dots; x++)
                {
                    var bit = job[band.Offset + r * band.WidthBytes + x / 8] & (0x80 >> (x % 8));
                    bitmap.SetPixel(x, y, bit != 0 ? SKColors.Black : SKColors.White);
                }
        }
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        Dump(name, data.ToArray());
    }

    // Records where each text line ends and how many frames are drawn, through the real Skia measurements.
    private sealed class MeasuringCanvas : IPrintCanvas
    {
        private readonly SkiaPrintCanvas _skia = new(new SKCanvas(new SKBitmap(10, 10)));
        public List<(string Text, float Right)> Lines { get; } = [];
        public int Frames { get; private set; }

        public IPrintFont CreateFont(PrintTypeface typeface, float sizePt, bool bold = false) => _skia.CreateFont(typeface, sizePt, bold);
        public float LineHeight(IPrintFont font) => _skia.LineHeight(font);
        public float MeasureWidth(string text, IPrintFont font) => _skia.MeasureWidth(text, font);
        public float MeasureTypographic(string text, IPrintFont font) => _skia.MeasureTypographic(text, font);
        public void DrawText(string text, IPrintFont font, float x, float y) => Lines.Add((text, x + MeasureWidth(text, font)));
        public void DrawTypographic(string text, IPrintFont font, float x, float y) => Lines.Add((text, x + MeasureTypographic(text, font)));
        public void DrawCentred(string text, IPrintFont font, float centreX, float y) => Lines.Add((text, centreX + MeasureTypographic(text, font) / 2));
        public void DrawCell(string text, IPrintFont font, float x, float y, float width, float height, bool centre) => Lines.Add((text, x + width));
        public void DrawRect(float x, float y, float width, float height, float penWidth, byte gray = 0) => Frames++;
        public void DrawLine(float x1, float y1, float x2, float y2, float penWidth, byte gray = 0) { }
        public PrintFontMetrics Metrics(IPrintFont font) => _skia.Metrics(font);
    }

    [Theory]
    [InlineData("TmxPaperCut/Paper Cut: *NoCut CutPerPage CutPerJob", "TmxPaperCut=CutPerJob")]
    [InlineData("DocCutType/Document Cut: *0NoCutDoc 1PartialCutDoc 2FullCutDoc\nPageCutType/Page Cut: *0NoCutPage 1PartialCutPage", "DocCutType=1PartialCutDoc")]
    [InlineData("CutMedia/Cut: *0 1", "CutMedia=1")]
    [InlineData("CutType/Cut: *None Full Partial", "CutType=Partial")]
    [InlineData("TmxPaperCut/Paper Cut: NoCut *CutPerPage CutPerJob", "")] // already cuts — the user's setting stays
    [InlineData("CutterInstalled/Cutter: *False True", "")]                 // hardware, not a cut
    [InlineData("PageSize/Media Size: *A4 Letter", "")]
    public void DriverCutOption_IsSwitchedOnWhenOff(string lpoptions, string expected)
    {
        var queue = CupsQueue.Parse("PageSize/Media Size: *X80MMY297MM\n" + lpoptions + "\n", null);
        Assert.Equal(expected, string.Join(" ", queue.CutOptions));
        Assert.Contains("-o", CupsPrinting.BuildLpArguments("T", "/tmp/a.pdf", null, raw: false, queue.CutOptions));
    }

    [Fact]
    public async Task PrintToPdf_IsLastInTheListAndSavesTheSlip()
    {
        if (OperatingSystem.IsWindows())
            return; // Windows has its own «Microsoft Print to PDF»
        var path = Path.Combine(Path.GetTempPath(), $"orientpyx-test-{Guid.NewGuid():N}.pdf");
        var prompt = new FakePdfPrompt(path);
        var service = new SplitPrintService(prompt);

        Assert.True(service.IsSupported);
        Assert.Equal(PdfPrinter.Name, service.GetInstalledPrinters()[^1]);
        Assert.DoesNotContain(PdfPrinter.Name, new SplitPrintService().GetInstalledPrinters());

        try
        {
            await service.PrintAsync(SplitPrintSample.Create(), Labels, new PrintSettings(PdfPrinter.Name, 80));
            Assert.Equal(PrintToPdfKind.SplitPrintout, prompt.Asked);
            AssertPdf(await File.ReadAllBytesAsync(path), pages: 1);
        }
        finally
        {
            File.Delete(path);
        }

        // Cancelled: nothing written, no error.
        await new SplitPrintService(new FakePdfPrompt(null)).PrintAsync(SplitPrintSample.Create(), Labels, new PrintSettings(PdfPrinter.Name, 56));
    }

    private sealed class FakePdfPrompt(string? path) : IPrintToPdfPrompt
    {
        public PrintToPdfKind? Asked { get; private set; }

        public Task<string?> AskPathAsync(PrintToPdfKind kind, CancellationToken cancellationToken = default)
        {
            Asked = kind;
            return Task.FromResult(path);
        }
    }
}
