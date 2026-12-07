---
paths:
  - "src/OrientPyx.DataAccess/Printing/**"
  - "src/OrientPyx.BusinessLogic/Interfaces/ISplitPrintService.cs"
  - "src/OrientPyx.BusinessLogic/Interfaces/IStatementPrintService.cs"
  - "src/OrientPyx.Presentation/ViewModels/Dialogs/*PrintSettings*"
  - "tests/OrientPyx.Tests/Core/PrintRenderingTests.cs"
---

# Printing (split slips, winners, statement)

Plan and decisions: `docs/macos-support-plan.md` (stage A).

- **One layout, two back-ends.** `ReceiptRenderer` (split slip), `WinnersRenderer` (призери) and `StatementRenderer`
  (відомість A4) draw on `IPrintCanvas` (`PrintCanvas.cs`, units = 1/100", font sizes pt, GDI semantics: a line from
  its top, `MeasureWidth` with GDI+'s side padding, `*Typographic` without). `IPageRenderer.Render(canvas, PageArea)`
  returns `PageResult(HasMore, UsedBottom)` and keeps its page cursor — make a fresh renderer for every pass.
- **Windows** = `GdiPrinting` + `GdiPrintCanvas` (Consolas / Times New Roman), the behaviour shipped before:
  `RollPaper` (driver's longest roll), `PrintPageArea` (driver's real bottom), 0.5" A4 margins. Everything GDI is
  `[SupportedOSPlatform("windows")]`; never touch `System.Drawing` outside it.
- **macOS / Linux** = CUPS (`CupsJobs`, `CupsPrinting`): `SkiaPrintCanvas` (Menlo / DejaVu Sans Mono, Times New Roman /
  Liberation Serif; a missing glyph falls back per character) → `SkiaPrinting`. A roll is recorded once as an
  `SKPicture` as long as its content; a **raw queue** (no PPD options in `lpoptions -l`) gets `EscPosRaster` (203 dpi,
  384/576 dots, `GS v 0` bands ≤ 255 rows, feed, partial cut, `lp -o raw`); a driver queue gets a PDF on
  `CupsRollPaper.Choose` — `Custom.WxHmm` of the slip's length when the driver takes custom sizes, else its longest
  roll (paged when the printout is longer), else the default paper; a driver cut option set to «no cut» (any keyword with «cut»: `TmxPaperCut`, `DocCutType`,
  `CutMedia`…) is switched on for the job (`CupsQueue.CutOptions`, per document before per page). A4 = paged PDF, `media=A4`. The tools run with
  `LC_ALL=C` (their output is localized). No mode switch in the UI: the queue type decides.
- **«OrientPyx Print to PDF»** (`PdfPrinter`, macOS / Linux only — Windows has «Microsoft Print to PDF»): the last
  entry of both printer lists (`PrinterList`); choosing it asks `IPrintToPdfPrompt` (BusinessLogic interface,
  Presentation's `PrintToPdfPrompt` = save dialog on the UI thread) and writes `CupsJobs.RollPdf` (one page of the
  slip's length) / `A4Pdf`; cancel = nothing, silently. The services take the prompt as an optional constructor
  argument (absent in a DataAccess-only host).
- `IsSupported` = Windows, CUPS present (`/usr/bin/lp` + `lpstat`) or the PDF printer; the interfaces and view-models are OS-free.
- SkiaSharp in DataAccess must stay the version `Avalonia.Skia` brings (one native libSkiaSharp in the app).
- Tests: `Core/PrintRenderingTests` (Skia rendering, PDF pages, ESC/POS bytes, lp args, lpstat / PPD parsing);
  `ORIENTPYX_PRINT_DUMP=<folder>` writes the PDFs and the decoded raster PNGs for a look. A real CUPS queue is checked
  by hand («Тестова роздруківка»).
