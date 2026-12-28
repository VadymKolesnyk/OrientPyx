using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// The buttons inside table rows («Дії», the delete bin, the day lock): one small square size, lower than the row's
/// minimum height, so they never make a row taller than its text (style <c>Button.rowButton</c>, App.axaml).
/// </summary>
internal static class RowButtons
{
    /// <summary>The width of a column holding <paramref name="count"/> buttons laid out by <see cref="Cell"/>.</summary>
    public static double ColumnWidth(int count) => 2 * SideMargin + count * Size + (count - 1) * Gap;

    /// <summary>A square button with a Lucide icon (<see cref="IconData"/>); the caller sets its command or click.</summary>
    /// <param name="tooltip">What the button does: the icon alone does not say it.</param>
    /// <param name="danger">A deleting button: a red icon on no background.</param>
    public static Button Icon(string? kind, string? tooltip = null, bool danger = false)
    {
        var button = new Button
        {
            Classes = { danger ? "danger" : "ghost", "rowButton", "square" },
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Content = new Icon { Kind = kind, Size = 14 },
        };
        if (tooltip is not null)
            ToolTip.SetTip(button, tooltip);
        return button;
    }

    /// <summary>The row's buttons side by side, starting where the column's header text does.</summary>
    public static StackPanel Cell(params Control[] buttons)
    {
        var panel = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = Gap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(SideMargin, 0, 0, 0),
        };
        panel.Children.AddRange(buttons);
        return panel;
    }

    private const double Size = 24;   // Button.rowButton
    private const double Gap = 4;
    private const double SideMargin = 10;
}
