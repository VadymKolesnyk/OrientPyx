using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// Draws one split-printout receipt onto an <see cref="IPrintCanvas"/> page (GDI on Windows, Skia elsewhere),
/// laid out to match the classic SportIdent split slip: a centred header block (printed-at, number+chip,
/// group+name, start/finish, result/length/pace) over a monospace passage table whose columns are
/// №ПП · КП · ЧАС (cumulative) · ЧАС П.(leg) · ДОВЖ (km) · ШВИДК (pace). Off-course punches keep a "*" in
/// the leftmost column. Holds the paint cursor across <see cref="Render"/> calls so a long passage can
/// flow onto a second page (rare). Everything is centred within the printer's <b>printable</b> area, so the
/// non-printable hardware margins on the left/right of a thermal roll don't push the layout off-centre.
/// </summary>
internal sealed class ReceiptRenderer : IPageRenderer
{
    // Minimal fixed left inset (hundredths of an inch) so content hugs the edge but the head still catches
    // every character: ~2 mm = 2 / 25.4 in ≈ 8 hundredths. Drawing in true paper coordinates
    // (OriginAtMargins=false), this is the ONLY left gap — no driver hard-margin adds to it.
    private const float SideInset = 8f;

    // A slightly wider right inset (~4 mm ≈ 16 hundredths) so the last column always keeps a small gap from
    // the roll's right edge. GDI's MeasureString underestimates the drawn width of a monospace string, so a
    // font sized to "just fit" used to clip the final column by half a character; the extra slack absorbs that.
    private const float RightInset = 16f;

    private readonly SplitPrintDocument _doc;
    private readonly SplitPrintLabels _labels;
    private readonly int _widthMm;
    private int _nextRow;

    public ReceiptRenderer(SplitPrintDocument doc, SplitPrintLabels labels, int widthMm)
    {
        _doc = doc;
        _labels = labels;
        _widthMm = widthMm;
    }

    /// <summary>The roll's laid-out width (hundredths of an inch): ≈ 54.6 mm on a 56 mm roll, ≈ 76.7 mm on 80 mm.</summary>
    public static float RollWidth(int widthMm) => widthMm > 56 ? 302f : 215f;

    public PageResult Render(IPrintCanvas g, PageArea page)
    {

        // Lay the slip out in TRUE paper coordinates (OriginAtMargins=false): (0,0) is the physical paper
        // corner. Left-align everything at a small fixed inset so the content hugs the left edge with only a
        // minimal gap — the driver's large, asymmetric non-printable margin no longer adds to it. This kills
        // the big empty band on the left of the receipt.
        var rollWidthHundredths = RollWidth(_widthMm);
        float left = SideInset;
        float right = rollWidthHundredths - RightInset;
        float y = SideInset + 4f;

        // Pick the largest font at which the widest table row still fits the roll width, so a narrow table
        // STRETCHES to fill the paper instead of leaving a wide empty margin (the under-filled slip in the
        // photo). The search floor (6 pt) keeps a wide table legible; the ceiling (12 pt) stops a very short
        // table on an 80 mm roll from blowing up to an absurd size.
        var fontSize = FitFontSize(g, right - left);

        using var headFont = g.CreateFont(PrintTypeface.Mono, fontSize, bold: true);
        using var monoFont = g.CreateFont(PrintTypeface.Mono, fontSize);
        using var monoBold = g.CreateFont(PrintTypeface.Mono, fontSize, bold: true);

        // The first page draws the whole header; a continuation page (overflow) jumps straight to the rows.
        if (_nextRow == 0)
        {
            y = DrawHeader(g, left, right, y, headFont);
            y += 2;
            y = DrawColumnHeader(g, left, y, monoBold);
        }

        var rowHeight = g.LineHeight(monoFont) + 1.5f;
        float bottom = page.Bottom - SideInset;
        for (; _nextRow < _doc.Rows.Count; _nextRow++)
        {
            var row = _doc.Rows[_nextRow];
            var takenOff = row.NeutralText.Length > 0 && _labels.NeutralRowLabel.Length > 0;
            if (y + (takenOff ? 2 : 1) * rowHeight > bottom)
                return new PageResult(true, y);
            DrawRow(g, row, left, y, monoFont);
            y += rowHeight;
            // «віднятий час»: what was taken off this leg, right under its time.
            if (takenOff)
            {
                DrawMono(g, " " + Compose(string.Empty, string.Empty, null, _labels.NeutralRowLabel, "-" + row.NeutralText,
                    string.Empty, string.Empty), monoBold, left, y);
                y += rowHeight;
            }
        }

        // Bottom section (set-course MP only): the prescribed correct order on one compact line, the
        // not-taken controls framed. Printed once the whole passage has fit, below the table.
        if (_doc.CorrectOrder.Count > 0)
            y = DrawCorrectOrder(g, left, right, y, monoFont, monoBold);

        return new PageResult(false, y);
    }

    // Frame of a missed control on the correct-order line, in em of the mono font: the digits' height (Consolas
    // cap height ≈ 0.64 em), the gap between them and the frame, and the pen (1/100" ≈ 2 dots of a 203 dpi head).
    private const float DigitHeightEm = 0.64f;
    private const float FramePadXEm = 0.2f;
    private const float FramePadYEm = 0.18f;
    private const float FramePenWidth = 1f;

    // The correct-order section: the title then the prescribed codes laid out on one line ("31 32 33 …"),
    // wrapping within the printable band when too long. A control the runner did not take in order is framed
    // in a thin rectangle (same weight as the rest), so the missing ones stand out at a glance.
    private float DrawCorrectOrder(IPrintCanvas g, float left, float right, float y,
        IPrintFont mono, IPrintFont monoBold)
    {
        var centreX = (left + right) / 2f;
        y += 4;
        y = DrawCentred(g, _labels.CorrectOrderTitle, monoBold, centreX, y);

        // Typographic layout measures the glyphs alone (no GDI+ side padding), so a frame hugs its code and the
        // gaps between codes are exact. The frame's height comes from the font's own metrics: centred on the
        // digits, inside the line, so a framed code on the next line never touches this one's frame.
        var metrics = g.Metrics(mono);
        var textHeight = metrics.LineHeight;
        var em = metrics.Em;
        var baseline = metrics.Ascent;
        var frameTop = baseline - em * (DigitHeightEm + FramePadYEm);
        var frameHeight = em * (DigitHeightEm + 2 * FramePadYEm);
        var padX = em * FramePadXEm;
        var gap = g.MeasureTypographic("0", mono);   // one monospace character
        var lineHeight = textHeight + 3f;

        // Lay tokens out left-to-right, wrapping to a new line when the next code would overflow the band.
        float x = left;
        foreach (var c in _doc.CorrectOrder)
        {
            var pad = c.Taken ? 0f : padX;
            var w = g.MeasureTypographic(c.Code, mono) + 2 * pad;
            if (x > left && x + w > right)   // wrap: this code won't fit on the current line
            {
                x = left;
                y += lineHeight;
            }
            g.DrawTypographic(c.Code, mono, x + pad, y);
            if (!c.Taken)
                g.DrawRect(x, y + frameTop, w, frameHeight, FramePenWidth);
            x += w + gap;
        }
        return y + lineHeight;
    }

    // The centred header block, drawn line by line. Only non-empty lines consume vertical space.
    private float DrawHeader(IPrintCanvas g, float left, float right, float y, IPrintFont font)
    {
        var centreX = (left + right) / 2f;
        // 1) Printed-at date + time.
        y = DrawCentred(g, $"{_doc.PrintedAt:dd.MM.yyyy HH:mm:ss}", font, centreX, y);

        // 2) №<number>  ЧІП №<chip> (+ "орендований" when a rental chip).
        var idParts = new List<string>(2);
        if (_doc.Number.Length > 0)
            idParts.Add($"№{_doc.Number}");
        if (_doc.ChipNumber.Length > 0)
        {
            var chip = $"{_labels.ChipLabel}{_doc.ChipNumber}";
            if (_doc.IsRentalChip)
                chip += $" ({_labels.RentalChipLabel})";
            idParts.Add(chip);
        }
        if (idParts.Count > 0)
            y = DrawCentred(g, string.Join("  ", idParts), font, centreX, y);

        // 3) <group>  <name>.
        var who = string.Join("  ", new[] { _doc.GroupName, _doc.FullName }.Where(s => s.Length > 0));
        if (who.Length > 0)
            y = DrawCentred(g, who, font, centreX, y);

        // 3a) Scatter («розсіювання») variant the runner was judged against: "Розсіювання: A". Blank otherwise.
        if (_doc.VariantCode.Length > 0)
            y = DrawCentred(g, $"{_labels.VariantLabel} {_doc.VariantCode}", font, centreX, y);

        // 4) СТАРТ <hh:mm:ss> ФІНІШ <hh:mm:ss.f>.
        var times = new List<string>(2);
        if (_doc.StartClock.Length > 0)
            times.Add($"{_labels.StartLabel} {_doc.StartClock}");
        if (_doc.FinishClock.Length > 0)
            times.Add($"{_labels.FinishLabel} {_doc.FinishClock}");
        if (times.Count > 0)
            y = DrawCentred(g, string.Join(" ", times), font, centreX, y);

        // 5) РЕЗ. <result> ДЛ. <km> СК.<pace> — plus the status when it isn't a plain OK.
        var summary = new List<string>(4);
        if (_doc.ResultText.Length > 0)
            summary.Add($"{_labels.ResultLabel} {_doc.ResultText}");
        if (_doc.TotalDistanceText.Length > 0)
            summary.Add($"{_labels.DistanceLabel} {_doc.TotalDistanceText}");
        if (_doc.AvgPaceText.Length > 0)
            summary.Add($"{_labels.AvgPaceLabel}{_doc.AvgPaceText}");
        if (summary.Count > 0)
            y = DrawCentred(g, string.Join(" ", summary), font, centreX, y);

        // 6) Current place in the group out of everyone read out: "МІСЦЕ НА ФІНІШІ: 3 з 7". Only an OK, placed
        // result has one, so it never shares the slip with the status line below.
        if (_doc.Place is { } place && _labels.PlaceLabel.Length > 0)
            y = DrawCentred(g, string.Format(_labels.PlaceLabel, place, _doc.ReadOutCount ?? place), font, centreX, y);

        // «Віднятий час на перегонах»: the time taken off the result, so the printed result matches the punch times.
        if (_doc.NeutralText.Length > 0 && _labels.NeutralLabel.Length > 0)
            y = DrawCentred(g, $"{_labels.NeutralLabel}: -{_doc.NeutralText}", font, centreX, y);

        if (_doc.FinishBeforeStart && _labels.FinishBeforeStartLabel.Length > 0)
            y = DrawCentred(g, _labels.FinishBeforeStartLabel, font, centreX, y);

        // Status when it isn't a plain OK; for MP we also spell out what it means (the missing/out-of-order
        // control), so the slip reads e.g. "Статус: MP - Бракує КП або порушено порядок: 33".
        if (_doc.StatusText.Length > 0 && _doc.StatusText != "OK")
        {
            var status = $"{_labels.StatusLabel}: {_doc.StatusText}";
            if (_doc.StatusDetail.Length > 0)
            {
                var label = _doc.StatusDetailKind switch
                {
                    FinishDetailKind.ControlCount => _labels.CountDetailLabel,
                    FinishDetailKind.CourseNotAssigned when _labels.NoCourseDetailLabel.Length > 0 => _labels.NoCourseDetailLabel,
                    _ => _labels.MpDetailLabel
                };
                status += $" - {string.Format(label, _doc.StatusDetail)}";
            }
            y = DrawCentred(g, status, font, centreX, y);
        }

        // Total points (rogaine) on its own line, mirroring the status line: "Сума балів: 12". When an
        // over-time penalty and/or a manual bonus applies, spell out the breakdown so the operator sees what
        // makes up the total: "Сума балів: X - Y + B = Z" (gross − penalty + bonus = final). Each of the
        // penalty/bonus terms appears only when present; with neither, just the final total is shown.
        if (_doc.TotalPointsText.Length > 0)
        {
            string points;
            if (_doc.PenaltyText.Length > 0 || _doc.BonusText.Length > 0)
            {
                points = _doc.GrossPointsText;
                if (_doc.PenaltyText.Length > 0)
                    points += $" - {_doc.PenaltyText}";
                if (_doc.BonusText.Length > 0)
                    // BonusText is already signed ("+2" / "-1"); show it as a "+ 2" / "- 1" term.
                    points += $" {_doc.BonusText[0]} {_doc.BonusText[1..]}";
                points += $" = {_doc.TotalPointsText}";
            }
            else
            {
                points = _doc.TotalPointsText;
            }
            y = DrawCentred(g, $"{_labels.TotalPointsLabel}: {points}", font, centreX, y);
        }

        return y;
    }

    // Width of the бал column in the passage table with points: "+10", or the finish penalty "-12".
    private const int PointsWidth = 4;

    // The passage table with points (rogaine, score by time) is one column wider than a set course's, so on the
    // 56 mm roll it leaves out the pace (ШВИДК — just the leg time over the distance; the header line keeps the
    // average) and the row still fits at a readable size. Every other table prints the pace.
    private bool ShowPace => !_doc.HasGeometry || _widthMm > 56;

    // The monospace column header, centred on the same width as the rows so the table sits in the middle.
    // A passage-less scored view gets its own compact header — №ПП КП БАЛ ЧАС — with the points column pulled
    // in right after the code (no off-course flag, no leg/distance/pace columns). The passage table keeps the
    // full layout; its leg-time header ("ЧАС П.") is nudged one position left vs its right-aligned data slot
    // (per request) so it doesn't crowd the distance header.
    private float DrawColumnHeader(IPrintCanvas g, float left, float y, IPrintFont mono)
    {
        // Compact scored layout (a scored view without a passage): №ПП КП БАЛ ЧАС.
        if (_doc.HasPoints && !_doc.HasGeometry)
            return DrawMono(g, CompactHeader(), mono, left, y);

        // The leg slot shifts one char left: pad it to width-1 (so it sits one space earlier) then add the
        // missing space back, keeping the row width. The header line has no off-course flag, so it gets the
        // same one-space lead as on-course rows.
        return DrawMono(g, " " + PassageHeader(), mono, left, y);
    }

    private string CompactHeader() =>
        $"{Pad(_labels.ColSeq, 3)} {PadRight(_labels.ColCode, 4)} {PadRight(_labels.ColPoints, 5)} {Pad(_labels.ColElapsed, 7)}";

    private string PassageHeader() =>
        Compose(_labels.ColSeq, _labels.ColCode, _labels.ColPoints, _labels.ColElapsed,
            Pad(_labels.ColLeg, 5) + " ", _labels.ColDistance, _labels.ColPace);

    // Largest Consolas size (≤ 12 pt, ≥ 6 pt) at which the widest fixed-width table line still fits the roll
    // width. Consolas is monospace, so the table's width is driven by its longest row; we measure that one
    // string at INCREASING sizes and keep the last that fits, so the table stretches to fill the paper
    // (instead of leaving an empty right margin) while never spilling past the roll edge.
    private float FitFontSize(IPrintCanvas g, float available)
    {
        var widest = WidestTableLine();
        var best = 6f;
        for (var size = 6f; size <= 12f; size += 0.25f)
        {
            using var f = g.CreateFont(PrintTypeface.Mono, size);
            if (g.MeasureWidth(widest, f) <= available)
                best = size;
            else
                break;
        }
        return best;
    }

    // The longest fixed-width line the table will draw, so FitFontSize can size to it. Headers and rows all
    // share the same column layout (same total character count), so any full row works — we build one from
    // the column header (it always uses every column) plus the leading off-course flag column, and the
    // trailing team mark when a row carries one. A passage-less scored view uses the compact №ПП КП БАЛ ЧАС
    // layout with no flag/leg/distance/pace columns.
    private string WidestTableLine()
    {
        if (_doc.HasPoints && !_doc.HasGeometry)
            return CompactHeader();

        var teamMark = _doc.Rows.Any(r => r.CountsForTeam) ? TeamMark : string.Empty;
        return "*" + PassageHeader() + teamMark;
    }

    // Rogaine: a trailing "*" flags a control that counts for the team (every team member punched it).
    private const string TeamMark = " *";

    private void DrawRow(IPrintCanvas g, SplitPrintRow row, float left, float y, IPrintFont mono)
    {
        // Compact scored layout (a scored view without a passage): №ПП КП БАЛ ЧАС — the points the runner
        // earned ("+3") in the БАЛ slot instead of an off-course "*" flag, the number/code shifted left.
        if (_doc.HasPoints && !_doc.HasGeometry)
        {
            var scored = $"{Pad(row.Index, 3)} {PadRight(row.Code, 4)} {PadRight(row.PointsText ?? string.Empty, 5)} {Pad(row.ElapsedText, 7)}";
            DrawMono(g, scored, mono, left, y);
            return;
        }

        var line = Compose(row.Index, row.Code, row.PointsText, row.ElapsedText, row.LegText, row.DistanceText, row.PaceText);
        // Off-course punches (on a score course: a foreign or repeated one, which scores nothing) are marked
        // with a leading "*" on the left so they stand out on a mono receipt.
        var prefix = row.OnCourse ? " " : "*";
        var teamMark = row.CountsForTeam ? TeamMark : string.Empty;
        DrawMono(g, prefix + line + teamMark, mono, left, y);
    }

    // Builds a fixed-width passage row string: seq(3) code(4) [бал(4) ]elapsed(7) leg(6) dist(6)[ pace(6)].
    // The бал column is present only for a scoring passage (HasGeometry); set course passes a null pointsText.
    // The pace is left out where ShowPace says so.
    private string Compose(string seq, string code, string? pointsText, string elapsed, string leg, string dist, string pace)
    {
        var pts = _doc.HasGeometry ? PadRight(pointsText ?? string.Empty, PointsWidth) + " " : string.Empty;
        var paceSlot = ShowPace ? " " + Pad(pace, 6) : string.Empty;
        return $"{Pad(seq, 3)} {PadRight(code, 4)} {pts}{Pad(elapsed, 7)} {Pad(leg, 6)} {Pad(dist, 6)}{paceSlot}";
    }

    // Draws a monospace line left-aligned at x (header and rows share the same left edge, so the columns
    // line up and the whole table hugs the left of the roll with only the minimal SideInset gap).
    private static float DrawMono(IPrintCanvas g, string text, IPrintFont font, float x, float y)
    {
        g.DrawText(text, font, x, y);
        return y + g.LineHeight(font) + 1.5f;
    }

    // Draws a proportional (header) line centred on centreX.
    private static float DrawCentred(IPrintCanvas g, string text, IPrintFont font, float centreX, float y)
    {
        g.DrawCentred(text, font, centreX, y);
        return y + g.LineHeight(font) + 1.5f;
    }

    private static string Pad(string s, int width) => (s ?? string.Empty).Length >= width
        ? s![..width]
        : (s ?? string.Empty).PadLeft(width);

    private static string PadRight(string s, int width) => (s ?? string.Empty).Length >= width
        ? s![..width]
        : (s ?? string.Empty).PadRight(width);
}
