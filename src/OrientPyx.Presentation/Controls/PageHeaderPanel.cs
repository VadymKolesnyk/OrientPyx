using Avalonia;
using Avalonia.Controls;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// A page's top line: the heading (first child) and the page's buttons (second child, a WrapPanel) at the right. The heading
/// always keeps the width of its title (and at least <see cref="HeadingMinWidth"/>), so on a narrow window the buttons wrap onto a second line instead of
/// pushing the title out and running off the edge.
/// </summary>
public sealed class PageHeaderPanel : Panel
{
    public static readonly StyledProperty<double> HeadingMinWidthProperty =
        AvaloniaProperty.Register<PageHeaderPanel, double>(nameof(HeadingMinWidth), 130);

    public double HeadingMinWidth
    {
        get => GetValue(HeadingMinWidthProperty);
        set => SetValue(HeadingMinWidthProperty, value);
    }

    static PageHeaderPanel() => AffectsMeasure<PageHeaderPanel>(HeadingMinWidthProperty);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Children.Count != 2)
            return base.MeasureOverride(availableSize);
        var (heading, actions) = (Children[0], Children[1]);
        heading.Measure(Size.Infinity);
        var title = (heading is Panel { Children: [var first, ..] } ? first : heading).DesiredSize.Width;
        var least = Math.Min(Math.Max(HeadingMinWidth, title), availableSize.Width / 2);
        actions.Measure(new Size(Math.Max(0, availableSize.Width - least), availableSize.Height));
        heading.Measure(new Size(Math.Max(0, availableSize.Width - actions.DesiredSize.Width), availableSize.Height));
        return new Size(heading.DesiredSize.Width + actions.DesiredSize.Width,
            Math.Max(heading.DesiredSize.Height, actions.DesiredSize.Height));
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        if (Children.Count != 2)
            return base.ArrangeOverride(finalSize);
        var width = Math.Min(finalSize.Width, Children[1].DesiredSize.Width);
        Children[0].Arrange(new Rect(0, 0, finalSize.Width - width, finalSize.Height));
        Children[1].Arrange(new Rect(finalSize.Width - width, 0, width, finalSize.Height));
        return finalSize;
    }
}
