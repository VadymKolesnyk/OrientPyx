using System.Reflection;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.VisualTree;

namespace OrientPyx.Tests.Support;

/// <summary>
/// The text a sheet cell shows. A resting editable cell (the app's internal <c>LazyEditCell</c>) draws its text itself
/// — it holds no TextBlock — so it is read through its public <c>Text</c> / <c>ShownTextBrush</c>; a read-only cell
/// shows a TextBlock.
/// </summary>
public static class CellLabels
{
    /// <summary>Every visible text under <paramref name="root"/> (itself included), in visual order.</summary>
    public static IEnumerable<(string? Text, IBrush? Brush)> Of(Control root)
    {
        foreach (var control in new[] { root }.Concat(root.GetVisualDescendants().OfType<Control>()))
        {
            if (!control.IsEffectivelyVisible)
                continue;
            if (control is TextBlock block)
                yield return (block.Text, block.Foreground);
            else if (IsRestingLazyCell(control))
                yield return (Read<string>(control, "Text"), Read<IBrush>(control, "ShownTextBrush"));
        }
    }

    /// <summary>The text a resting lazy cell draws, or null for any other control.</summary>
    public static string? RestingText(Control control) => IsRestingLazyCell(control) ? Read<string>(control, "Text") : null;

    private static bool IsRestingLazyCell(Control control)
    {
        for (var type = control.GetType(); type is not null; type = type.BaseType)
        {
            if (type.Name == "LazyEditCell")
                return Read<object>(control, "Editor") is null;
        }
        return false;
    }

    private static T? Read<T>(Control control, string property) where T : class
        => control.GetType().GetProperty(property, BindingFlags.Public | BindingFlags.Instance)!.GetValue(control) as T;
}
