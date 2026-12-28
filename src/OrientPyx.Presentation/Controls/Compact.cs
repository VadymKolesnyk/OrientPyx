using Avalonia;
using Avalonia.Controls;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// How much room the interface has, measured in its own pixels (the window divided by the interface size, so a large size
/// on a big screen counts too). The main window sets both values and they inherit down the tree; styles use the window's
/// <c>compact</c> class.
/// </summary>
public static class Compact
{
    private const double NarrowWidth = 900;
    private const double LowHeight = 600;

    /// <summary>Too narrow for long button captions (<see cref="ShortLabel"/>).</summary>
    public static readonly AttachedProperty<bool> IsNarrowProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsNarrow", typeof(Compact), inherits: true);

    /// <summary>Narrow or low: smaller paddings, and large dialogs take the whole window (<see cref="DialogHost"/>).</summary>
    public static readonly AttachedProperty<bool> IsCompactProperty =
        AvaloniaProperty.RegisterAttached<Control, bool>("IsCompact", typeof(Compact), inherits: true);

    public static bool GetIsNarrow(Control control) => control.GetValue(IsNarrowProperty);

    public static void SetIsNarrow(Control control, bool value) => control.SetValue(IsNarrowProperty, value);

    public static bool GetIsCompact(Control control) => control.GetValue(IsCompactProperty);

    public static void SetIsCompact(Control control, bool value) => control.SetValue(IsCompactProperty, value);

    /// <summary>Marks <paramref name="window"/> for the room left at <paramref name="scale"/>.</summary>
    public static void Apply(Window window, double scale)
    {
        var width = window.ClientSize.Width / scale;
        var height = window.ClientSize.Height / scale;
        if (width <= 0 || height <= 0)
            return;
        var compact = width < NarrowWidth || height < LowHeight;
        SetIsNarrow(window, width < NarrowWidth);
        SetIsCompact(window, compact);
        window.Classes.Set("compact", compact);
    }
}
