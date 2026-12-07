using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace OrientPyx.Presentation.Services;

/// <summary>Where a top-menu item goes in the macOS menu bar (<see cref="MacWindowMenu"/>).</summary>
public enum MacMenuPlacement
{
    /// <summary>Where it stands in the window's menu.</summary>
    Default,
    /// <summary>Left out: the application menu («OrientPyx») has it — Settings, About, Quit.</summary>
    AppMenu,
    /// <summary>Only in the menu bar (the window's menu keeps it hidden) — the standard «Вікно» menu.</summary>
    MacOnly,
}

/// <summary>
/// Attached properties of the window's top menu items for the macOS menu bar. The window's <see cref="Menu"/> is the
/// one declaration of the menus on every platform; these only say where an item lands on a Mac.
/// </summary>
public sealed class MacMenu
{
    private MacMenu()
    {
    }

    public static readonly AttachedProperty<MacMenuPlacement> PlacementProperty =
        AvaloniaProperty.RegisterAttached<MacMenu, MenuItem, MacMenuPlacement>("Placement");

    /// <summary>
    /// The macOS key equivalent shown at the item (and handled by the menu bar). Not for keys the window already
    /// handles (⌘Z — the menu bar would take it from text boxes too); only for Mac-only items such as ⌘M.
    /// </summary>
    public static readonly AttachedProperty<KeyGesture?> GestureProperty =
        AvaloniaProperty.RegisterAttached<MacMenu, MenuItem, KeyGesture?>("Gesture");

    public static MacMenuPlacement GetPlacement(MenuItem item) => item.GetValue(PlacementProperty);
    public static void SetPlacement(MenuItem item, MacMenuPlacement value) => item.SetValue(PlacementProperty, value);
    public static KeyGesture? GetGesture(MenuItem item) => item.GetValue(GestureProperty);
    public static void SetGesture(MenuItem item, KeyGesture? value) => item.SetValue(GestureProperty, value);
}
