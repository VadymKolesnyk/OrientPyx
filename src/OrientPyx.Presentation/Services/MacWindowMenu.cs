using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// macOS: the window's top menu (Файл, Змагання, Учасники, …) moves to the system menu bar, after the
/// application menu of <see cref="MacAppMenu"/>, and the in-window <see cref="Menu"/> is hidden. That menu stays the
/// one declaration of the menus: each native item mirrors its menu item's header, visibility and command as they
/// change (language switch, a competition opened, plugin items rebuilt), so a new item in the XAML appears here by
/// itself. <see cref="MacMenu.PlacementProperty"/> moves an item for the Mac (left out / Mac only).
/// A top-level item that is itself a command («Учасники», «Панель») gets a one-item submenu — a menu-bar title only
/// opens a menu. Separators left leading, trailing or doubled by hidden items are hidden.
/// </summary>
public static class MacWindowMenu
{
    /// <summary>Keeps the menu in the window — set by the headless test host (no menu bar there; the shots need it).</summary>
    public static bool Disabled { get; set; }

    internal static void Attach(Window window, Menu source)
    {
        if (!OperatingSystem.IsMacOS() || Disabled)
            return;

        var menu = new NativeMenu();
        Mirror(menu, source.Items, topLevel: true);
        NativeMenu.SetMenu(window, menu);
        source.IsVisible = false;
    }

    private static void Mirror(NativeMenu target, ItemCollection items, bool topLevel)
    {
        Fill(target, items, topLevel);
        items.CollectionChanged += (_, _) => Fill(target, items, topLevel);
    }

    private static void Fill(NativeMenu target, ItemCollection items, bool topLevel)
    {
        target.Items.Clear();
        var separators = new Dictionary<NativeMenuItemSeparator, Separator>();
        void Normalize() => NormalizeSeparators(target, separators);

        foreach (var item in items)
        {
            if (item is Separator separator)
            {
                var native = new NativeMenuItemSeparator();
                separators[native] = separator;
                separator.PropertyChanged += (_, e) =>
                {
                    if (e.Property == Visual.IsVisibleProperty)
                        Normalize();
                };
                target.Items.Add(native);
                continue;
            }
            if (item is not MenuItem menuItem)
                continue;

            var placement = MacMenu.GetPlacement(menuItem);
            if (placement == MacMenuPlacement.AppMenu)
                continue;
            target.Items.Add(MirrorItem(menuItem, topLevel, Normalize));
        }
        Normalize();
    }

    private static NativeMenuItem MirrorItem(MenuItem source, bool topLevel, Action visibilityChanged)
    {
        var native = new NativeMenuItem();
        Track(source, native, visibilityChanged);

        if (source.Items.Count > 0)
        {
            var submenu = new NativeMenu();
            Mirror(submenu, source.Items, topLevel: false);
            // «Правка» refreshes its undo / redo headers when it opens.
            submenu.Opening += (_, _) => source.RaiseEvent(new RoutedEventArgs(MenuItem.SubmenuOpenedEvent, source));
            native.Menu = submenu;
        }
        else if (topLevel)
        {
            var only = new NativeMenuItem();
            Track(source, only, null);
            WireClick(source, only);
            native.Menu = new NativeMenu { only };
        }
        else
        {
            WireClick(source, native);
        }
        return native;
    }

    // The bindings resolve after the window gets its DataContext, so everything is copied again on every change.
    private static void Track(MenuItem source, NativeMenuItem native, Action? visibilityChanged)
    {
        var macOnly = MacMenu.GetPlacement(source) == MacMenuPlacement.MacOnly;
        native.Gesture = MacMenu.GetGesture(source);

        void Sync()
        {
            native.Header = source.Header?.ToString();
            var visible = macOnly || source.IsVisible;
            var visibilityChanges = native.IsVisible != visible;
            native.IsVisible = visible;
            native.IsEnabled = source.IsEnabled;
            if (source.Items.Count == 0)
            {
                native.Command = source.Command;
                native.CommandParameter = source.CommandParameter;
            }
            if (visibilityChanges)
                visibilityChanged?.Invoke();
        }

        Sync();
        source.PropertyChanged += (_, e) =>
        {
            if (e.Property == MenuItem.HeaderProperty
                || e.Property == MenuItem.IsVisibleProperty
                || e.Property == MenuItem.IsEnabledProperty
                || e.Property == MenuItem.CommandProperty
                || e.Property == MenuItem.CommandParameterProperty)
                Sync();
        };
    }

    // An item with a Click handler instead of a command («Документація», «Згорнути»).
    private static void WireClick(MenuItem source, NativeMenuItem native) =>
        native.Click += (_, _) =>
        {
            if (source.Command is null)
                source.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent, source));
        };

    // A separator shows only between two visible items, once.
    private static void NormalizeSeparators(NativeMenu menu, Dictionary<NativeMenuItemSeparator, Separator> separators)
    {
        NativeMenuItemSeparator? pending = null;
        var seenItem = false;
        foreach (var item in menu.Items)
        {
            if (item is NativeMenuItemSeparator native)
            {
                native.IsVisible = false;
                if (seenItem && separators.TryGetValue(native, out var source) && source.IsVisible)
                    pending ??= native;
            }
            else if (item is NativeMenuItem { IsVisible: true })
            {
                if (pending is not null)
                    pending.IsVisible = true;
                pending = null;
                seenItem = true;
            }
        }
    }
}
