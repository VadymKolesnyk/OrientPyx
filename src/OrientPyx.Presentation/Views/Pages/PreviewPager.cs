using System.Collections.Generic;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.Presentation.Views.Pages;

/// <summary>The footer a preview prints at the bottom of every page: the software, the generation stamp and the page
/// label («Сторінка») the pager numbers, in the document's font size.</summary>
internal sealed record PreviewFooter(string Software, string Generated, string PageLabel, double FontSize);

/// <summary>
/// Splits a code-built protocol preview (one <see cref="Grid"/> of auto-height rows on the white sheet of a protocol
/// page) into A4 pages, the way the .docx breaks it: the rows are measured once, a group's caption and header rows stay
/// with its first row (and a block marked to keep together moves to the next page whole), and between two pages it
/// inserts the rest of the page, the bottom margin with the footer in it (where Word places it), a grey gap that cuts
/// the sheet into pages and the next page's top margin (<see cref="PreviewSheet"/>). The last page is filled to its
/// full height and gets its bottom margin and footer too. Page 1 starts below the page's header (the editable lines
/// above the table): a header of another height only moves the breaks — no row is built or measured again.
/// </summary>
internal sealed class PreviewPager
{
    // The grey gap between two pages, and how far it runs past the sheet's sides (over its shadow).
    private const double PageGap = 18;
    private const double GapBleed = 16;

    private static readonly IBrush DefaultGapBrush = new SolidColorBrush(Color.FromRgb(0xEE, 0xF0, 0xF4));
    private static readonly IBrush DefaultEdgeBrush = new SolidColorBrush(Color.FromRgb(0xD0, 0xD4, 0xDC));
    private static readonly IBrush FooterBrush = new SolidColorBrush(Color.FromRgb(0x55, 0x55, 0x55));
    private static readonly FontFamily Serif = new("Times New Roman");

    private readonly Grid _host;

    // The paged table: its rows' heights, its controls with their row before paging, the parts the pager added.
    private readonly List<(Control Control, int Row)> _content = [];
    private readonly List<Control> _parts = [];
    private double[] _heights = [];
    private IReadOnlySet<int> _keep = new HashSet<int>();
    private PreviewFooter? _footer;
    private bool _landscape;
    private int _columns;
    private double _offsetUsed;
    private bool _paged;
    private int _repages;

    public PreviewPager(Grid host)
    {
        _host = host;
        _host.LayoutUpdated += OnLayoutUpdated;
    }

    /// <summary>The breaks moved (the header above the table changed height): the grid's new row count, for a control
    /// that spans every row.</summary>
    public event Action<int>? Repaged;

    /// <summary>The table is being cleared: nothing is paged until the next <see cref="Paginate"/>.</summary>
    public void Reset()
    {
        _paged = false;
        _content.Clear();
        _parts.Clear();
    }

    /// <summary>
    /// Pages the built grid: <paramref name="keepWithNext"/> marks the rows that stay on the page of the row after them
    /// (captions, header rows, the rows of a block kept together). Rows are renumbered; add whatever spans every row (a
    /// drag line) after this call, over the returned row count, and follow <see cref="Repaged"/>.
    /// </summary>
    public int Paginate(bool landscape, IReadOnlySet<int> keepWithNext, PreviewFooter? footer)
    {
        _landscape = landscape;
        _keep = keepWithNext;
        _footer = footer;
        _columns = _host.ColumnDefinitions.Count;
        _host.UseLayoutRounding = false;
        _heights = MeasureRows();
        _content.Clear();
        foreach (var child in _host.Children)
            _content.Add((child, Grid.GetRow(child)));
        _parts.Clear();
        _repages = 0;
        _paged = true;
        return Layout(FirstPageOffset() ?? 0);
    }

    // Each row's tallest cell at its column width (the grid measures them the same way, so its layout reuses these
    // measures); a cell over several rows (a two-tier header's leading caption) adds what it needs beyond them to the
    // last of them.
    private double[] MeasureRows()
    {
        var rows = _host.RowDefinitions.Count;
        var widths = new double[_columns];
        for (var c = 0; c < _columns; c++)
            widths[c] = _host.ColumnDefinitions[c].Width.Value;

        var heights = new double[rows];
        var spanned = new List<(int Row, int Span, double Height)>();
        foreach (var child in _host.Children)
        {
            var row = Grid.GetRow(child);
            var span = Math.Max(1, Grid.GetRowSpan(child));
            if (row < 0 || row + span > rows)
                continue;
            var from = Math.Clamp(Grid.GetColumn(child), 0, Math.Max(0, _columns - 1));
            var to = Math.Min(_columns, from + Math.Max(1, Grid.GetColumnSpan(child)));
            var width = 0.0;
            for (var c = from; c < to; c++)
                width += widths[c];
            Unrounded(child);
            child.Measure(new Size(width, double.PositiveInfinity));
            if (span == 1)
                heights[row] = Math.Max(heights[row], child.DesiredSize.Height);
            else
                spanned.Add((row, span, child.DesiredSize.Height));
        }
        foreach (var (row, span, height) in spanned)
        {
            var have = Sum(heights, row, row + span - 1);
            if (height > have)
                heights[row + span - 1] += height - have;
        }
        return heights;
    }

    // Puts the breaks for page 1 starting <paramref name="offset"/> below its printable top; returns the row count.
    private int Layout(double offset)
    {
        _offsetUsed = offset;
        foreach (var part in _parts)
            _host.Children.Remove(part);
        _parts.Clear();

        var rows = _heights.Length;
        var available = PreviewSheet.ContentHeight(_landscape);

        // Where the pages break: before a block (a run of rows kept with the next) that does not fit the rest of the
        // page — unless it starts the page, or is taller than a page (then its rows go one by one).
        var breaks = new List<(int Row, double Filler)>();
        var (y, top, r) = (offset, offset, 0);
        while (r < rows)
        {
            var end = r;
            while (_keep.Contains(end) && end + 1 < rows)
                end++;
            var block = Sum(_heights, r, end);
            if (block > available - 0.5)
                (end, block) = (r, _heights[r]);
            if (y + block > available + 0.5 && y > top + 0.5)
            {
                breaks.Add((r, Math.Max(0, available - y)));
                (y, top) = (0, 0);
            }
            y += block;
            r = end + 1;
        }
        var lastRest = Math.Max(0, available - y);

        // Renumber the rows: each break is a row of its own before its row; the last page's rest is the last row.
        var shift = new int[rows];
        for (int i = 0, b = 0; i < rows; i++)
        {
            while (b < breaks.Count && breaks[b].Row <= i)
                b++;
            shift[i] = i + b;
        }
        foreach (var (control, row) in _content)
            if (row >= 0 && row < rows)
                Grid.SetRow(control, shift[row]);

        var sheet = Sheet();
        var gapBrush = (sheet?.Parent as Border)?.Background ?? DefaultGapBrush;
        var edgeBrush = sheet?.BorderBrush ?? DefaultEdgeBrush;
        for (var b = 0; b < breaks.Count; b++)
            AddPart(PageBreak(breaks[b].Filler, b + 1, gapBrush, edgeBrush), breaks[b].Row + b);
        var last = new StackPanel();
        last.Children.Add(new Border { Height = lastRest });
        last.Children.Add(BottomMargin(breaks.Count + 1));
        AddPart(last, rows + breaks.Count);

        var count = rows + breaks.Count + 1;
        if (_host.RowDefinitions.Count != count)
        {
            _host.RowDefinitions.Clear();
            for (var i = 0; i < count; i++)
                _host.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
        }
        return count;
    }

    private static double Sum(double[] heights, int from, int to)
    {
        var sum = 0.0;
        for (var i = from; i <= to; i++)
            sum += heights[i];
        return sum;
    }

    // Layout rounding would round every row up to a whole device pixel (15.3 px → 16 px at 100 %): a page would hold
    // fewer rows than the .docx's. The preview's rows keep their exact heights.
    private static void Unrounded(Control control)
    {
        control.UseLayoutRounding = false;
        switch (control)
        {
            case Border { Child: Control child }:
                Unrounded(child);
                break;
            case Panel panel:
                foreach (var child in panel.Children)
                    Unrounded(child);
                break;
        }
    }

    private void AddPart(Control element, int row)
    {
        Unrounded(element);
        Grid.SetRow(element, row);
        Grid.SetColumn(element, 0);
        Grid.SetColumnSpan(element, Math.Max(1, _columns));
        _host.Children.Add(element);
        _parts.Add(element);
    }

    // The rest of a page, its bottom margin with the footer, the grey gap and the next page's top margin.
    private Control PageBreak(double rest, int page, IBrush gapBrush, IBrush edgeBrush)
    {
        var outside = PreviewSheet.Margin + PreviewSheet.Border;
        var panel = new StackPanel();
        panel.Children.Add(new Border { Height = rest });
        panel.Children.Add(BottomMargin(page));
        panel.Children.Add(new Border { Height = PreviewSheet.Border, Background = edgeBrush, Margin = new Thickness(-outside, 0) });
        panel.Children.Add(new Border { Height = PageGap, Background = gapBrush, Margin = new Thickness(-outside - GapBleed, 0) });
        panel.Children.Add(new Border { Height = PreviewSheet.Border, Background = edgeBrush, Margin = new Thickness(-outside, 0) });
        panel.Children.Add(new Border { Height = PreviewSheet.Margin });
        return panel;
    }

    // A page's bottom margin with its footer where Word puts it: the footer's bottom 360 twips above the page's edge.
    private Control BottomMargin(int page)
    {
        var zone = new Grid { Height = PreviewSheet.Margin };
        if (_footer is { } footer)
        {
            var row = FooterRow(footer, page);
            row.VerticalAlignment = VerticalAlignment.Bottom;
            row.Margin = new Thickness(0, 0, 0, PreviewSheet.FooterDistance);
            zone.Children.Add(row);
        }
        return zone;
    }

    // The footer as the .docx prints it: the software left, the stamp centred, the page number right.
    private static Control FooterRow(PreviewFooter footer, int page)
    {
        var number = page.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var label = footer.PageLabel.Length > 0 ? $"{footer.PageLabel} {number}" : number;
        var grid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto,*") };
        grid.Children.Add(FooterText(footer.Software, 0, HorizontalAlignment.Left, footer.FontSize));
        grid.Children.Add(FooterText(footer.Generated, 1, HorizontalAlignment.Center, footer.FontSize));
        grid.Children.Add(FooterText(label, 2, HorizontalAlignment.Right, footer.FontSize));
        return grid;
    }

    private static TextBlock FooterText(string text, int column, HorizontalAlignment alignment, double fontSize)
    {
        var block = new TextBlock
        {
            Text = text,
            FontFamily = Serif,
            FontSize = fontSize,
            Foreground = FooterBrush,
            HorizontalAlignment = alignment
        };
        Grid.SetColumn(block, column);
        return block;
    }

    // The white sheet the table sits on: the nearest Border around it.
    private Border? Sheet()
    {
        for (var parent = _host.Parent; parent is not null; parent = parent.Parent)
            if (parent is Border border)
                return border;
        return null;
    }

    // Where the table starts below the top of page 1's printable area (the page header above it); null until laid out.
    private double? FirstPageOffset()
    {
        if (Sheet() is not { } sheet || sheet.Bounds.Height <= 0)
            return null;
        return _host.TranslatePoint(default, sheet) is { } at
            ? at.Y - sheet.BorderThickness.Top - sheet.Padding.Top
            : null;
    }

    // After a layout: a header of another height moves the breaks. Only the breaks are placed again — no row is built
    // or measured anew; three moves in a row without a settled layout between them stop it (a layout that never settles
    // cannot loop).
    private void OnLayoutUpdated(object? sender, EventArgs e)
    {
        if (!_paged || !_host.IsEffectivelyVisible || FirstPageOffset() is not { } offset)
            return;
        if (Math.Abs(offset - _offsetUsed) <= 0.5)
        {
            _repages = 0;
            return;
        }
        if (_repages >= 3)
            return;
        _repages++;
        Dispatcher.UIThread.Post(() =>
        {
            if (_paged && FirstPageOffset() is { } now && Math.Abs(now - _offsetUsed) > 0.5)
                Repaged?.Invoke(Layout(now));
        });
    }
}

/// <summary>
/// The officials' block as the preview draws it — the .docx block (DocxProtocolParts) in pixels: an empty line above it,
/// set 1 cm in, at most 18 cm wide, the role and the name, one line a row.
/// </summary>
internal static class PreviewOfficialsBlock
{
    // The .docx block's measures (twips); Word's default cell margin (108 twips) puts the text in from the cell edge.
    private const double IndentTwips = 567;
    private const double MaxWidthTwips = 10206;
    private const double CellMarginTwips = 108;
    private static readonly double[] Columns = [0.4, 0.6];

    public static Control Build(IReadOnlyList<ProtocolOfficial> officials, bool landscape, double fontSize)
    {
        var printable = PreviewSheet.ContentWidth(landscape);
        var width = Math.Min(printable - PreviewSheet.Twips(IndentTwips), PreviewSheet.Twips(MaxWidthTwips));

        var grid = new Grid
        {
            Margin = new Thickness(PreviewSheet.Twips(IndentTwips), fontSize * PreviewSheet.LineFactor, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = width
        };
        foreach (var share in Columns)
            grid.ColumnDefinitions.Add(new ColumnDefinition(new GridLength(share, GridUnitType.Star)));
        for (var i = 0; i < officials.Count; i++)
        {
            grid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            Add(grid, Text(officials[i].Role, fontSize), i, 0);
            Add(grid, Text(officials[i].NameWithCategory, fontSize), i, 1);
        }
        return grid;
    }

    private static TextBlock Text(string text, double fontSize) => new()
    {
        Text = text,
        FontFamily = new FontFamily("Times New Roman"),
        FontSize = fontSize,
        Foreground = Brushes.Black,
        LineHeight = PreviewSheet.LineHeightFor(fontSize),
        Padding = new Thickness(PreviewSheet.Twips(CellMarginTwips), 0),
        TextWrapping = TextWrapping.Wrap
    };

    private static void Add(Grid grid, Control control, int row, int column)
    {
        Grid.SetRow(control, row);
        Grid.SetColumn(control, column);
        grid.Children.Add(control);
    }
}
