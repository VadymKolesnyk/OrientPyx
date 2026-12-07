using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.DataAccess.Printing;

/// <summary>
/// Draws the winners («призери») printout onto a thermal-roll page: a centred header (title, competition, date),
/// then each group — a bold, centred group name, then its prize places, each a bold place heading ("1 місце" /
/// "2 третіх місця") over one line per winner ("ПІБ … результат"). A shared place lists all its runners under the
/// one heading. Holds a paint cursor across <see cref="Render"/> calls so a long list flows onto more pages.
/// </summary>
internal sealed class WinnersRenderer : IPageRenderer
{
    private const float SideInset = 8f;
    private const float RightInset = 16f;

    private readonly WinnersPrintDocument _doc;
    private readonly WinnersPrintPrintLabels _labels;
    private readonly int _widthMm;

    // Flattened work list so a long printout can resume on a continuation page: each item is either a group
    // caption, a place heading, or a winner line. Built once, consumed by index across pages.
    private readonly List<Line> _lines = [];
    private int _nextLine;
    private bool _built;

    public WinnersRenderer(WinnersPrintDocument doc, WinnersPrintPrintLabels labels, int widthMm)
    {
        _doc = doc;
        _labels = labels;
        _widthMm = widthMm;
    }

    public PageResult Render(IPrintCanvas g, PageArea page)
    {
        var rollWidth = ReceiptRenderer.RollWidth(_widthMm);
        float left = SideInset;
        float right = rollWidth - RightInset;
        var centreX = (left + right) / 2f;
        float y = SideInset + 4f;

        // Font sized so the widest winner line still fits the roll (mono keeps columns aligned).
        var fontSize = FitFontSize(g, right - left);
        using var titleFont = g.CreateFont(PrintTypeface.Mono, fontSize + 1f, bold: true);
        using var boldFont = g.CreateFont(PrintTypeface.Mono, fontSize, bold: true);
        using var font = g.CreateFont(PrintTypeface.Mono, fontSize);

        if (!_built)
        {
            BuildLines();
            _built = true;
        }

        // The header block prints once, on the first page.
        if (_nextLine == 0)
        {
            if (_labels.HeaderTitle.Length > 0)
                y = DrawCentred(g, _labels.HeaderTitle, titleFont, centreX, y);
            if (_doc.CompetitionName.Length > 0)
                y = DrawCentred(g, _doc.CompetitionName, boldFont, centreX, y);
            if (_doc.Title.Length > 0)
                y = DrawCentred(g, _doc.Title, font, centreX, y);
            if (_doc.DateText.Length > 0)
                y = DrawCentred(g, _doc.DateText, font, centreX, y);
            y += 4f;
        }

        var lineHeight = g.LineHeight(font) + 1.5f;
        float bottom = page.Bottom - SideInset;
        var pageTop = y;
        for (; _nextLine < _lines.Count; _nextLine++)
        {
            var line = _lines[_nextLine];

            // A group moves whole to the next page when it doesn't fit the rest of this one: a roll printer cuts
            // every page off, so a group must not be torn in two (one taller than a page still flows line by line).
            // Something is always drawn on a fresh page, so a page too short for even one line can't loop forever.
            var needed = line.Kind == LineKind.Group ? GroupHeight(_nextLine, lineHeight) : lineHeight;
            if (y > pageTop && y + needed > bottom)
                return new PageResult(true, y);

            switch (line.Kind)
            {
                case LineKind.Group:
                    y += 2f;
                    y = DrawCentred(g, line.Text, boldFont, centreX, y);
                    break;
                case LineKind.PlaceHeading:
                    y = DrawMono(g, line.Text, boldFont, left, y);
                    break;
                default:
                    y = DrawMono(g, line.Text, font, left, y);
                    break;
            }
        }

        return new PageResult(false, y);
    }

    // Flattens the document into printable lines. Each winner line is "  <name> … <result>" right-padded so the
    // result hugs the right edge; the place heading sits above its winners.
    private void BuildLines()
    {
        foreach (var group in _doc.Groups)
        {
            if (group.Places.Count == 0)
                continue;
            _lines.Add(new Line(LineKind.Group, group.GroupName));
            foreach (var place in group.Places)
            {
                _lines.Add(new Line(LineKind.PlaceHeading, place.Heading));
                foreach (var w in place.Winners)
                {
                    var text = w.ResultText.Length > 0 ? $"  {w.FullName}  —  {w.ResultText}" : $"  {w.FullName}";
                    _lines.Add(new Line(LineKind.Winner, text));
                }
            }
        }
    }

    // Height of the group whose caption is line `start`: the gap above the caption plus every line up to the next group.
    private float GroupHeight(int start, float lineHeight)
    {
        var end = start + 1;
        while (end < _lines.Count && _lines[end].Kind != LineKind.Group)
            end++;
        return 2f + (end - start) * lineHeight;
    }

    // Largest Consolas size (≤ 12 pt, ≥ 6 pt) at which the widest winner/heading line still fits the roll width.
    private float FitFontSize(IPrintCanvas g, float available)
    {
        var widest = _doc.Groups
            .SelectMany(gr => gr.Places.SelectMany(p =>
                new[] { p.Heading }.Concat(p.Winners.Select(w =>
                    w.ResultText.Length > 0 ? $"  {w.FullName}  —  {w.ResultText}" : $"  {w.FullName}"))))
            .DefaultIfEmpty(string.Empty)
            .OrderByDescending(s => s.Length)
            .First();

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

    private static float DrawMono(IPrintCanvas g, string text, IPrintFont font, float x, float y)
    {
        g.DrawText(text, font, x, y);
        return y + g.LineHeight(font) + 1.5f;
    }

    private static float DrawCentred(IPrintCanvas g, string text, IPrintFont font, float centreX, float y)
    {
        g.DrawCentred(text, font, centreX, y);
        return y + g.LineHeight(font) + 1.5f;
    }

    private enum LineKind { Group, PlaceHeading, Winner }

    private sealed record Line(LineKind Kind, string Text);
}
