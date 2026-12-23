using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Chrome;
using Avalonia.Input;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// macOS: the window's top bar (its menu is in the system menu bar, see <see cref="MacWindowMenu"/>) takes the place of
/// the title bar — the content extends under it, the bar draws the title beside the system's window buttons and holds
/// the indicators (background processes, network role). In full screen macOS hides its own title bar; the top bar is
/// ordinary content, so the indicators stay on screen.
/// </summary>
internal static class MacTitleBar
{
    // The system's three window buttons with their margin; they don't grow with the interface size.
    private const double WindowButtonsWidth = 80;
    private const double DefaultHeight = 28;

    internal static void Attach(Window window, Panel bar, TextBlock title, params Control[] indicators)
    {
        if (!OperatingSystem.IsMacOS() || MacWindowMenu.Disabled)
            return;

        window.ExtendClientAreaToDecorationsHint = true;
        // A drag moves the window and a double click zooms it; the indicators keep their clicks.
        WindowDecorationProperties.SetElementRole(bar, WindowDecorationsElementRole.TitleBar);
        foreach (var indicator in indicators)
            WindowDecorationProperties.SetElementRole(indicator, WindowDecorationsElementRole.User);
        // Without a background the empty part of the bar is not hit by the pointer.
        bar.Bind(Panel.BackgroundProperty, bar.GetResourceObservable("SurfaceCard"));
        title.IsVisible = true;

        var height = DefaultHeight;

        void Arrange()
        {
            // Zero in full screen: the bar keeps the height it had.
            if (window.WindowDecorationMargin.Top > 0)
                height = window.WindowDecorationMargin.Top;
            // The bar lies inside the interface-size transform, the system title bar doesn't.
            var scale = bar.TransformToVisual(window)?.M22 is > 0 and var s ? s : 1;
            bar.MinHeight = height / scale;

            // The same margin on both sides keeps the title in the middle of the window.
            var side = WindowButtonsWidth / scale;
            foreach (var indicator in indicators)
                if (indicator.IsVisible)
                    side = Math.Max(side, bar.Bounds.Width - indicator.Bounds.Left + 8);
            title.Margin = new Thickness(side, 0);
            title.Opacity = window.IsActive ? 1 : 0.5;
        }

        window.PropertyChanged += (_, e) =>
        {
            if (e.Property == Window.WindowDecorationMarginProperty || e.Property == WindowBase.IsActiveProperty)
                Arrange();
        };
        // Also raised when the interface size changes: the scaled bar gets another width.
        bar.SizeChanged += (_, _) => Arrange();
        foreach (var indicator in indicators)
        {
            indicator.PropertyChanged += (_, e) =>
            {
                if (e.Property == Visual.BoundsProperty || e.Property == Visual.IsVisibleProperty)
                    Arrange();
            };
        }
        Arrange();
    }
}
