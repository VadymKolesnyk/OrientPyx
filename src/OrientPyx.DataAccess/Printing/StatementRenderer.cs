using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// Draws a participant statement onto A4 pages: the centred header block (subtitle / competition name / bold
/// title / date·type·venue), the applied-filters line, then the flat table — a boxed header row followed by
/// border-less data rows. Column widths are content-sized then scaled to the printable width (same shape as the
/// .docx / preview), so the print matches. Own-chip cells (per <see cref="ResultProtocolBodyRow.BoldCells"/>)
/// are drawn bold. Holds a paint cursor across <see cref="Render"/> calls so a long list flows onto more
/// pages, re-drawing the column header at the top of each. Draws on an <see cref="IPrintCanvas"/> (GDI on Windows,
/// Skia → PDF elsewhere).
/// </summary>
internal sealed class StatementRenderer : IPageRenderer
{
    private const float BodyFontSize = 9.5f;
    private const float TitleFontSize = 13f;
    private const float CellPadX = 3f;   // horizontal text inset inside a cell
    private const float RowPadY = 2f;    // vertical inset above/below a row's text

    private readonly ResultProtocolDocument _doc;
    private readonly IReadOnlyList<ResultProtocolBodyRow> _rows;

    private float[] _columnWidths = [];
    private int _nextRow;
    private bool _widthsComputed;

    public StatementRenderer(ResultProtocolDocument doc)
    {
        _doc = doc;
        // A statement is a single flat section (the builder emits one).
        _rows = doc.Sections.Count > 0 ? doc.Sections[0].Rows : [];
    }

    public PageResult Render(IPrintCanvas g, PageArea page)
    {
        float left = page.Left;
        float top = page.Top;
        float right = page.Right;
        float bottom = page.Bottom;
        var centreX = (left + right) / 2f;
        float y = top;

        using var titleFont = g.CreateFont(PrintTypeface.Serif, TitleFontSize, bold: true);
        using var headFont = g.CreateFont(PrintTypeface.Serif, BodyFontSize);
        using var bodyFont = g.CreateFont(PrintTypeface.Serif, BodyFontSize);
        using var boldFont = g.CreateFont(PrintTypeface.Serif, BodyFontSize, bold: true);

        if (!_widthsComputed)
        {
            _columnWidths = ComputeColumnWidths(g, headFont, right - left);
            _widthsComputed = true;
        }

        // The statement has no header block — only the applied-filters heading (centred, bold), printed once on
        // the first page over the table.
        if (_nextRow == 0)
        {
            if (_doc.FilterSummary.Length > 0)
            {
                y = DrawCentred(g, _doc.FilterSummary, titleFont, centreX, y);
                y += 6f;
            }
        }

        // Column header row (boxed), repeated at the top of each page.
        var rowHeight = g.LineHeight(bodyFont) + 2 * RowPadY;
        y = DrawHeaderRow(g, boldFont, left, y, rowHeight);

        for (; _nextRow < _rows.Count; _nextRow++)
        {
            if (y + rowHeight > bottom)
                return new PageResult(true, y);
            DrawBodyRow(g, _rows[_nextRow], bodyFont, boldFont, left, y, rowHeight);
            y += rowHeight;
        }

        return new PageResult(false, y);
    }

    // A boxed header row: each caption centred in its column, with a full cell border.
    private float DrawHeaderRow(IPrintCanvas g, IPrintFont font, float left, float y, float rowHeight)
    {
        float x = left;
        for (var c = 0; c < _doc.ColumnHeaders.Count && c < _columnWidths.Length; c++)
        {
            var w = _columnWidths[c];
            g.DrawRect(x, y, w, rowHeight, 0.7f, 0x33);
            DrawCellText(g, _doc.ColumnHeaders[c], font, x, y, w, rowHeight, centre: true);
            x += w;
        }
        return y + rowHeight;
    }

    // A body row: each cell left-aligned, drawn bold when its BoldCells mask (own chip) says so; a hairline
    // under the row keeps the table readable without a full grid.
    private void DrawBodyRow(IPrintCanvas g, ResultProtocolBodyRow row,
        IPrintFont font, IPrintFont boldFont, float left, float y, float rowHeight)
    {
        float x = left;
        for (var c = 0; c < _doc.ColumnHeaders.Count && c < _columnWidths.Length; c++)
        {
            var w = _columnWidths[c];
            var text = c < row.Cells.Count ? row.Cells[c] : string.Empty;
            var bold = row.IsTeamHeader || (row.BoldCells is { } mask && c < mask.Count && mask[c]);
            DrawCellText(g, text, bold ? boldFont : font, x, y, w, rowHeight, centre: false);
            x += w;
        }
        g.DrawLine(left, y + rowHeight, x, y + rowHeight, 0.5f, 0xC8);
    }

    private static void DrawCellText(IPrintCanvas g, string text, IPrintFont font,
        float x, float y, float w, float rowHeight, bool centre) =>
        g.DrawCell(text ?? string.Empty, font, x + CellPadX, y + RowPadY, w - 2 * CellPadX, rowHeight - 2 * RowPadY, centre);

    // Content-proportional column widths: each column sized to the widest of its header caption and its cells,
    // then scaled to fill the printable width (or scaled DOWN when the natural widths overflow the page). Mirrors
    // the shape of the .docx/preview sizing so the printed table matches; a simple single-pass scale is enough
    // here since the print target is fixed A4.
    private float[] ComputeColumnWidths(IPrintCanvas g, IPrintFont font, float available)
    {
        var count = _doc.ColumnHeaders.Count;
        if (count == 0)
            return [];

        var natural = new float[count];
        for (var c = 0; c < count; c++)
        {
            var widest = g.MeasureWidth(_doc.ColumnHeaders[c], font);
            foreach (var row in _rows)
            {
                if (c >= row.Cells.Count)
                    continue;
                var cw = g.MeasureWidth(row.Cells[c], font);
                if (cw > widest)
                    widest = cw;
            }
            natural[c] = widest + 2 * CellPadX + 4f;
        }

        var total = natural.Sum();
        if (total <= 0)
            return natural;

        // Scale every column proportionally to exactly fill the printable width (up when narrow, down when wide).
        var scale = available / total;
        for (var c = 0; c < count; c++)
            natural[c] *= scale;
        return natural;
    }

    private static float DrawCentred(IPrintCanvas g, string text, IPrintFont font, float centreX, float y)
    {
        g.DrawCentred(text, font, centreX, y);
        return y + g.LineHeight(font) + 1.5f;
    }
}
