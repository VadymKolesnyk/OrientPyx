using System.Reflection;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// The body's row panel: a <see cref="VirtualizingStackPanel"/> that doesn't rebuild every row as its realized range
/// reaches the top of the list. Avalonia (12.0.4) takes row 0 as the anchor whenever the range it measures starts at 0,
/// without looking at the rows it already has, and — row 0 not being realized yet — recycles all of them as after a
/// jump: a whole screen built anew each time a scroll (or the buffer above the viewport) reached the top. Starting that
/// range a hair below 0 makes it find the anchor among the realized rows and add only the rows above them. A real jump
/// (the realized rows far below) still finds no anchor and rebuilds, as it should. Should the private field be renamed by
/// an Avalonia update, the panel just behaves as the stock one (tests/Ui/SheetArrowScrollTests reaches the top).
/// </summary>
internal sealed class SheetRowsPanel : VirtualizingStackPanel
{
    private static readonly FieldInfo? MeasuredRange = typeof(VirtualizingStackPanel)
        .GetField("_lastMeasuredExtendedViewport", BindingFlags.NonPublic | BindingFlags.Instance);

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Orientation == Orientation.Vertical && FirstRealizedIndex > 0
            && MeasuredRange?.GetValue(this) is Rect range && range.Y == 0 && range.Height > 0.01)
            MeasuredRange.SetValue(this, new Rect(range.X, 0.01, range.Width, range.Height - 0.01));
        return base.MeasureOverride(availableSize);
    }
}
