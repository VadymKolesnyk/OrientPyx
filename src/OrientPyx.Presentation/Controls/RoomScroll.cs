using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// Gives its content at least <see cref="LeastWidth"/>×<see cref="LeastHeight"/>: when the window leaves less (a large
/// interface size on a small screen), the content keeps that size and scrolls instead of being cut. With enough room it is
/// not there at all. The content always gets a finite size, so tables inside keep their own scrolling.
/// </summary>
public sealed class RoomScroll : ScrollViewer
{
    public static readonly StyledProperty<double> LeastWidthProperty =
        AvaloniaProperty.Register<RoomScroll, double>(nameof(LeastWidth));

    public static readonly StyledProperty<double> LeastHeightProperty =
        AvaloniaProperty.Register<RoomScroll, double>(nameof(LeastHeight));

    // What a scroll bar takes from the content next to it.
    private const double BarSize = 14;

    static RoomScroll() => AffectsMeasure<RoomScroll>(LeastWidthProperty, LeastHeightProperty);

    public double LeastWidth
    {
        get => GetValue(LeastWidthProperty);
        set => SetValue(LeastWidthProperty, value);
    }

    public double LeastHeight
    {
        get => GetValue(LeastHeightProperty);
        set => SetValue(LeastHeightProperty, value);
    }

    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Content is Layoutable content && double.IsFinite(availableSize.Width) && double.IsFinite(availableSize.Height))
        {
            var (width, height) = (availableSize.Width, availableSize.Height);
            var across = width < LeastWidth;
            var down = height - (across ? BarSize : 0) < LeastHeight;
            across = width - (down ? BarSize : 0) < LeastWidth;
            HorizontalScrollBarVisibility = across ? ScrollBarVisibility.Visible : ScrollBarVisibility.Disabled;
            VerticalScrollBarVisibility = down ? ScrollBarVisibility.Visible : ScrollBarVisibility.Disabled;
            var margin = content.Margin;
            content.Width = Math.Max(0, Math.Max(LeastWidth, width - (down ? BarSize : 0)) - margin.Left - margin.Right);
            content.Height = Math.Max(0, Math.Max(LeastHeight, height - (across ? BarSize : 0)) - margin.Top - margin.Bottom);
        }
        return base.MeasureOverride(availableSize);
    }
}
