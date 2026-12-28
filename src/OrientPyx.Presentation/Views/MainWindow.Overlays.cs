using Avalonia;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using OrientPyx.Presentation.ViewModels;

namespace OrientPyx.Presentation.Views;

/// <summary>
/// The keyboard of a dialog covered by the settings: it is disabled meanwhile, which takes its focus away, and gets the
/// focus back when it is on top again, so that Escape closes it. Enter and Escape must not press its default / cancel
/// button from under the settings either: those buttons listen on the window and do not look whether the dialog is enabled.
/// </summary>
public partial class MainWindow
{
    private WeakReference<InputElement>? _dialogFocus;

    private void AttachOverlays()
    {
        // Added before any dialog's button listens on the window, so it comes first.
        AddHandler(KeyDownEvent, (_, e) =>
        {
            if (e.Key is Key.Enter or Key.Escape && DataContext is MainWindowViewModel { IsDialogCovered: true })
                e.Handled = true;
        }, RoutingStrategies.Bubble);

        DialogsBackdrop.AddHandler(GotFocusEvent, (_, e) =>
        {
            if (e.Source is InputElement element)
                _dialogFocus = new WeakReference<InputElement>(element);
        }, RoutingStrategies.Bubble, handledEventsToo: true);

        DialogsBackdrop.PropertyChanged += (_, e) =>
        {
            if (e.Property != IsEnabledProperty || !DialogsBackdrop.IsEnabled || !DialogsBackdrop.IsVisible)
                return;
            Dispatcher.UIThread.Post(() =>
            {
                if (DialogsBackdrop is not { IsVisible: true, IsEnabled: true })
                    return;
                // The view is built again when another dialog was shown in between: then its first control.
                if (_dialogFocus is null || !_dialogFocus.TryGetTarget(out var element) || !element.IsAttachedToVisualTree())
                    element = DialogsBackdrop.GetVisualDescendants().OfType<InputElement>()
                        .FirstOrDefault(x => x is { Focusable: true, IsEffectivelyEnabled: true, IsEffectivelyVisible: true });
                element?.Focus();
            });
        };
    }
}
