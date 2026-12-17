using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Immutable;

namespace OrientPyx.Presentation.Views.Pages;

/// <summary>
/// The rules of one row of a code-built protocol preview, drawn by one control across the row instead of a Border
/// round every cell (a protocol of hundreds of rows builds and lays out half the controls): with no edges, the faint
/// hairline under a row of a border-less table; with edges, the row's box — its top and bottom rule and a vertical rule
/// at each edge (the row's sides included). It takes no height: the cells give the row its height.
/// </summary>
internal sealed class PreviewRowLines : Control
{
    private readonly double[] _edges;
    private readonly ImmutablePen _pen;

    public PreviewRowLines(double[] edges, IBrush brush, double thickness)
    {
        _edges = edges;
        _pen = new ImmutablePen(brush.ToImmutable(), thickness);
        IsHitTestVisible = false;
    }

    /// <summary>The x of every rule of a row: 0, the start of each slot after the first, and the row's width.</summary>
    public static double[] Edges(IReadOnlyList<double> widths, IEnumerable<int> slotStarts)
    {
        var at = new double[widths.Count + 1];
        for (var c = 0; c < widths.Count; c++)
            at[c + 1] = at[c] + widths[c];
        var edges = new List<double> { 0 };
        foreach (var start in slotStarts)
            if (start > 0)
                edges.Add(at[start]);
        edges.Add(at[widths.Count]);
        return [.. edges];
    }

    protected override Size MeasureOverride(Size availableSize) => default;

    public override void Render(DrawingContext context)
    {
        var (width, height) = (Bounds.Width, Bounds.Height);
        var half = _pen.Thickness / 2;
        if (_edges.Length == 0)
        {
            context.DrawLine(_pen, new Point(0, height - half), new Point(width, height - half));
            return;
        }
        context.DrawLine(_pen, new Point(0, half), new Point(width, half));
        context.DrawLine(_pen, new Point(0, height - half), new Point(width, height - half));
        foreach (var edge in _edges)
        {
            var x = Math.Clamp(edge, half, Math.Max(half, width - half));
            context.DrawLine(_pen, new Point(x, 0), new Point(x, height));
        }
    }
}
