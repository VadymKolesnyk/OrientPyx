using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// The macOS application menu (the bold «OrientPyx» menu next to the Apple menu): «Про OrientPyx», «Налаштування…» (⌘,),
/// then the system items, translated. Avalonia's macOS backend builds this menu itself when the platform starts — before
/// any of our code — as «About Avalonia» + Services, Hide ⌘H, Hide Others, Show All, Quit ⌘Q, and keeps exporting that
/// one <see cref="NativeMenu"/> instance: a menu set later with <c>NativeMenu.SetMenu(app, …)</c> is never shown. So we
/// edit the existing menu in place (replace «About Avalonia», rename the system items by their Avalonia headers).
/// Its commands arrive with the main window (<see cref="Bind"/>). The window's own menus follow it in the menu bar
/// (<see cref="MacWindowMenu"/>). Windows / Linux keep everything in the window's menu.
/// </summary>
internal static class MacAppMenu
{
    // Avalonia's own headers (Avalonia.Native AvaloniaNativeMenuExporter) → our keys.
    private const string AvaloniaAbout = "About Avalonia";
    private static readonly (string Header, string Key)[] SystemItems =
    [
        ("Services", "Menu.Mac.Services"),
        ("Hide Others", "Menu.Mac.HideOthers"),
        ("Show All", "Menu.Mac.ShowAll"),
        ("Quit", "Menu.Mac.Quit"),
    ];

    private static NativeMenuItem? _about;
    private static NativeMenuItem? _settings;

    public static void Attach(Application app, ILocalizationService localization)
    {
        if (!OperatingSystem.IsMacOS())
            return;

        var about = new NativeMenuItem();
        var settings = new NativeMenuItem { Gesture = new KeyGesture(Key.OemComma, KeyModifiers.Meta) };
        var renamed = new List<(NativeMenuItem Item, string Key)>();

        var menu = NativeMenu.GetMenu(app);
        if (menu is null)
        {
            // Not built by the backend (yet): ours becomes the menu, the backend adds the system items to it.
            menu = new NativeMenu();
            NativeMenu.SetMenu(app, menu);
        }
        else
        {
            foreach (var item in menu.Items.OfType<NativeMenuItem>().ToList())
            {
                if (item.Header == AvaloniaAbout)
                    menu.Items.Remove(item);
                else if (item.Header?.StartsWith("Hide ", StringComparison.Ordinal) == true && item.Header != "Hide Others")
                    renamed.Add((item, "Menu.Mac.Hide"));
                else if (SystemItems.FirstOrDefault(s => s.Header == item.Header).Key is { } key)
                    renamed.Add((item, key));
            }
            // The backend's list starts with a separator (it followed «About Avalonia»); ours goes before it.
        }
        menu.Items.Insert(0, about);
        menu.Items.Insert(1, new NativeMenuItemSeparator());
        menu.Items.Insert(2, settings);

        void SetTexts()
        {
            about.Header = localization.Get("Menu.Mac.About");
            settings.Header = localization.Get("Menu.Mac.Settings");
            foreach (var (item, key) in renamed)
                item.Header = localization.Get(key);
        }

        SetTexts();
        // The language can change at run time (Settings); the service raises its change on the UI thread.
        localization.PropertyChanged += (_, _) => Dispatcher.UIThread.Post(SetTexts);
        (_about, _settings) = (about, settings);
    }

    public static void Bind(MainWindowViewModel viewModel)
    {
        if (_about is null || _settings is null)
            return;
        _about.Command = viewModel.OpenAboutCommand;
        _settings.Command = viewModel.OpenSettingsCommand;
    }
}
