using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// A vertical scroller for a page or dialog body whose table takes «the rest of the height» (a <see cref="FillPanel"/>
/// inside). While everything fits nothing scrolls; when the window is too low for the table's <c>MinHeight</c>, the body
/// scrolls instead of the table shrinking to nothing or running over what is below it. A plain ScrollViewer cannot hold a
/// SheetTable: it offers infinite height and the table would build every row.
/// </summary>
public sealed class FitScroll : ScrollViewer
{
    protected override Type StyleKeyOverride => typeof(ScrollViewer);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Content is FillPanel panel)
            panel.ViewportHeight = availableSize.Height;
        return base.MeasureOverride(availableSize);
    }
}

/// <summary>
/// Stacks its children; the one marked <c>FillPanel.Fill="True"</c> gets the height the others leave in the
/// <see cref="FitScroll"/> around it, but never less than its own <c>MinHeight</c>.
/// </summary>
public sealed class FillPanel : Panel
{
    public static readonly AttachedProperty<bool> FillProperty =
        AvaloniaProperty.RegisterAttached<FillPanel, Control, bool>("Fill");

    private double _viewportHeight = double.PositiveInfinity;

    public static bool GetFill(Control control) => control.GetValue(FillProperty);

    public static void SetFill(Control control, bool value) => control.SetValue(FillProperty, value);

    internal double ViewportHeight
    {
        get => _viewportHeight;
        set
        {
            if (_viewportHeight.Equals(value))
                return;
            _viewportHeight = value;
            InvalidateMeasure();
        }
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        double width = 0, used = 0;
        Control? fill = null;
        foreach (var child in Children)
        {
            if (fill is null && GetFill(child))
            {
                fill = child;
                continue;
            }
            child.Measure(new Size(availableSize.Width, double.PositiveInfinity));
            width = Math.Max(width, child.DesiredSize.Width);
            used += child.DesiredSize.Height;
        }

        if (fill is { IsVisible: true })
        {
            var least = fill.MinHeight + fill.Margin.Top + fill.Margin.Bottom;
            fill.Measure(new Size(availableSize.Width, Math.Max(least, ViewportHeight - used)));
            width = Math.Max(width, fill.DesiredSize.Width);
            used += fill.DesiredSize.Height;
        }
        return new Size(width, used);
    }

    protected override Size ArrangeOverride(Size finalSize)
    {
        var fill = Children.FirstOrDefault(GetFill);
        var others = Children.Where(c => !ReferenceEquals(c, fill)).Sum(c => c.DesiredSize.Height);
        double y = 0;
        foreach (var child in Children)
        {
            var height = ReferenceEquals(child, fill) && child.IsVisible
                ? Math.Max(child.DesiredSize.Height, finalSize.Height - others)
                : child.DesiredSize.Height;
            child.Arrange(new Rect(0, y, finalSize.Width, height));
            y += height;
        }
        return finalSize;
    }
}
