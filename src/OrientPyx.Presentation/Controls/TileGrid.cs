using Avalonia;
using Avalonia.Controls;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// Lays tiles out over the whole width: as many in a row as fit at <see cref="MinTileWidth"/>, all rows as evenly filled as
/// possible (six tiles where five fit = 3 + 3) and every row stretched to the full width, so nothing stays empty at the
/// right. The tiles of a row share its width and the height of the tallest one.
/// </summary>
public sealed class TileGrid : Panel
{
    public static readonly StyledProperty<double> MinTileWidthProperty =
        AvaloniaProperty.Register<TileGrid, double>(nameof(MinTileWidth), 232);

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<TileGrid, double>(nameof(Spacing), 10);

    static TileGrid() => AffectsMeasure<TileGrid>(MinTileWidthProperty, SpacingProperty);

    public double MinTileWidth
    {
        get => GetValue(MinTileWidthProperty);
        set => SetValue(MinTileWidthProperty, value);
    }

    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double height = 0, width = 0;
        foreach (var row in Rows(availableSize.Width))
        {
            var tileWidth = TileWidth(availableSize.Width, row.Length);
            foreach (var tile in row)
                tile.Measure(new Size(Math.Floor(tileWidth), double.PositiveInfinity));
            height += row.Max(t => t.DesiredSize.Height) + (height > 0 ? Spacing : 0);
            width = Math.Max(width, row.Sum(t => t.DesiredSize.Width) + Spacing * (row.Length - 1));
        }
        return new Size(double.IsFinite(availableSize.Width) ? availableSize.Width : width, height);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        double y = 0;
        foreach (var row in Rows(finalSize.Width))
        {
            var tileWidth = TileWidth(finalSize.Width, row.Length);
            var height = row.Max(t => t.DesiredSize.Height);
            for (var i = 0; i < row.Length; i++)
            {
                // Whole pixels: layout rounding would widen every tile and push the last one's edge out of the panel.
                var left = Math.Round(i * (tileWidth + Spacing));
                var right = i == row.Length - 1 ? Math.Floor(finalSize.Width) : Math.Round(left + tileWidth);
                row[i].Arrange(new Rect(left, y, Math.Max(0, right - left), height));
            }
            y += height + Spacing;
        }
        return finalSize;
    }

    private double TileWidth(double width, int count) => Math.Max(0, (width - Spacing * (count - 1)) / count);

    private IEnumerable<Control[]> Rows(double width)
    {
        var tiles = Children.Where(c => c.IsVisible).ToArray();
        if (tiles.Length == 0)
            yield break;
        var fit = double.IsFinite(width)
            ? Math.Clamp((int)((width + Spacing) / (MinTileWidth + Spacing)), 1, tiles.Length)
            : tiles.Length;
        var rows = (tiles.Length + fit - 1) / fit;
        for (int row = 0, start = 0; row < rows; row++)
        {
            // The first rows take the tiles that don't divide evenly.
            var count = tiles.Length / rows + (row < tiles.Length % rows ? 1 : 0);
            yield return tiles[start..(start + count)];
            start += count;
        }
    }
}
