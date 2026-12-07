using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using OrientPyx.Localization;
using OrientPyx.Presentation.ViewModels;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// The macOS application menu (the bold «OrientPyx» menu next to the Apple menu): «Про OrientPyx», «Налаштування…» (⌘,).
/// Avalonia appends the system items after ours (Services, Hide ⌘H, Hide Others, Show All, Quit ⌘Q); without a menu
/// of our own it shows «About Avalonia» there. Windows / Linux keep everything in the window's «Файл» menu.
/// </summary>
internal static class MacAppMenu
{
    public static void Attach(Application app, MainWindowViewModel viewModel, ILocalizationService localization)
    {
        if (!OperatingSystem.IsMacOS())
            return;

        var about = new NativeMenuItem { Command = viewModel.OpenAboutCommand };
        var settings = new NativeMenuItem
        {
            Command = viewModel.OpenSettingsCommand,
            Gesture = new KeyGesture(Key.OemComma, KeyModifiers.Meta)
        };

        void SetTexts()
        {
            about.Header = localization.Get("Menu.Mac.About");
            settings.Header = localization.Get("Menu.Mac.Settings");
        }

        SetTexts();
        // The language can change at run time (Settings); the service raises its change on the UI thread.
        localization.PropertyChanged += (_, _) => Dispatcher.UIThread.Post(SetTexts);

        var menu = new NativeMenu();
        menu.Add(about);
        menu.Add(new NativeMenuItemSeparator());
        menu.Add(settings);
        NativeMenu.SetMenu(app, menu);
    }
}
