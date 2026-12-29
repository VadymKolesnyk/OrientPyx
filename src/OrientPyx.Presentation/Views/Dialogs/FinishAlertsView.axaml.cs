using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.Views.Dialogs;

public partial class FinishAlertsView : UserControl
{
    public FinishAlertsView() => InitializeComponent();

    // Esc closes the dialog regardless of which control inside holds focus (mirrors AppUpdatedView).
    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && DataContext is FinishAlertsViewModel vm)
        {
            vm.CloseCommand.Execute(null);
            e.Handled = true;
            return;
        }

        base.OnKeyDown(e);
    }

    // The notification switches of the system, beside the open dialog: the judge comes back and presses the eye again.
    private void OnOpenNotificationSettings(object? sender, RoutedEventArgs e)
    {
        if (DataContext is FinishAlertsViewModel vm && TopLevel.GetTopLevel(this)?.Launcher is { } launcher)
            launcher.LaunchUriAsync(vm.NotificationSettingsPage).Forget();
    }
}
