using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Dialogs;

/// <summary>
/// «Налаштування сповіщень» (the bell on the «Зчитка на фініші» auto-read panel): how the finish judge is told about a
/// rental chip due back (toast, Windows notification, «дзінь-дон»), an unknown chip and a runner with no start time
/// (Windows notification, the same three beeps the moment they are read), and whether those alerts flash the taskbar button while the window is minimized.
/// Every switch is written straight to this computer's <see cref="IUiPreferencesService"/> — there is nothing to save;
/// the eye shows an example of the toast / Windows notification, «▶» plays the sound to check the volume.
/// </summary>
public sealed partial class FinishAlertsViewModel : ObservableObject
{
    private readonly TaskCompletionSource<bool> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    // The chips of the examples — made up, like the runner (whose name and group are translated).
    private const string SampleRentalChip = "8001023";
    private const string SampleRunnerNumber = "57";
    private const string SampleUnknownChip = "8001099";

    private static readonly TimeSpan AskingAfter = TimeSpan.FromSeconds(1);

    private readonly IUiPreferencesService _preferences;
    private readonly IDesktopAlerts _alerts;
    private readonly IToastService _toasts;

    public FinishAlertsViewModel(
        ILocalizationService localization, IUiPreferencesService preferences, IDesktopAlerts alerts, IToastService toasts)
    {
        Localization = localization;
        _preferences = preferences;
        _alerts = alerts;
        _toasts = toasts;
        _collectChipToast = preferences.CollectChipToast;
        _collectChipSound = preferences.CollectChipSound;
        _unknownChipSound = preferences.UnknownChipSound;
        _collectChipSystemNotification = preferences.CollectChipSystemNotification;
        _unknownChipSystemNotification = preferences.UnknownChipSystemNotification;
        _missingStartSound = preferences.MissingStartSound;
        _missingStartSystemNotification = preferences.MissingStartSystemNotification;
        _flashWhenInactive = preferences.FlashWhenInactive;
    }

    public ILocalizationService Localization { get; }

    /// <summary>False where the OS gives us no way to play a sound — the sound switches and «▶» are disabled.</summary>
    public bool CanPlaySound => _alerts.CanPlaySound;

    /// <summary>False where the OS has no taskbar flash / Dock bounce — the switch is disabled.</summary>
    public bool CanRequestAttention => _alerts.CanRequestAttention;

    /// <summary>Windows 10 1809+ or macOS 11+ in the app bundle — elsewhere the «Системне сповіщення» column is not shown.</summary>
    public bool CanShowNotifications => _alerts.CanShowNotifications;

    [ObservableProperty]
    private bool _collectChipToast;

    [ObservableProperty]
    private bool _collectChipSound;

    [ObservableProperty]
    private bool _unknownChipSound;

    [ObservableProperty]
    private bool _collectChipSystemNotification;

    [ObservableProperty]
    private bool _unknownChipSystemNotification;

    [ObservableProperty]
    private bool _missingStartSound;

    [ObservableProperty]
    private bool _missingStartSystemNotification;

    [ObservableProperty]
    private bool _flashWhenInactive;

    /// <summary>The line under the switches after an example notification: macOS is asking for permission, or notifications
    /// are switched off in the system; null = nothing to say.</summary>
    [ObservableProperty]
    private string? _notificationHint;

    /// <summary>Notifications are switched off in the system — the hint offers its settings page.</summary>
    [ObservableProperty]
    private bool _notificationsDenied;

    public Uri NotificationSettingsPage => _alerts.NotificationSettingsPage;

    partial void OnCollectChipToastChanged(bool value) => _preferences.CollectChipToast = value;

    partial void OnCollectChipSoundChanged(bool value) => _preferences.CollectChipSound = value;

    partial void OnUnknownChipSoundChanged(bool value) => _preferences.UnknownChipSound = value;

    partial void OnCollectChipSystemNotificationChanged(bool value) => _preferences.CollectChipSystemNotification = value;

    partial void OnUnknownChipSystemNotificationChanged(bool value) => _preferences.UnknownChipSystemNotification = value;

    partial void OnMissingStartSoundChanged(bool value) => _preferences.MissingStartSound = value;

    partial void OnMissingStartSystemNotificationChanged(bool value) => _preferences.MissingStartSystemNotification = value;

    partial void OnFlashWhenInactiveChanged(bool value) => _preferences.FlashWhenInactive = value;

    /// <summary>Completes when the dialog is closed (the result is unused — every switch is already saved).</summary>
    public Task<bool> Completion => _completion.Task;

    [RelayCommand]
    private void PreviewCollectChip() => _alerts.Preview(FinishAlert.CollectChip);

    /// <summary>The eye in «У програмі»: the toast in the window's corner, as a read-out would show it.</summary>
    [RelayCommand]
    private void ShowCollectChipToast()
    {
        var (title, message) = SampleCollectChip();
        _toasts.Show(title, message);
    }

    /// <summary>The eye in «Системне сповіщення»: the system notification, shown now although the window is active.</summary>
    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ShowCollectChipNotificationAsync()
    {
        var (title, message) = SampleCollectChip();
        return PreviewNotificationAsync(FinishAlert.CollectChip, title, message);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ShowUnknownChipNotificationAsync()
    {
        var (title, message) = FinishAlertTexts.UnknownChip(Localization, SampleUnknownChip);
        return PreviewNotificationAsync(FinishAlert.UnknownChip, title, message);
    }

    [RelayCommand(AllowConcurrentExecutions = true)]
    private Task ShowMissingStartNotificationAsync()
    {
        var (title, message) = FinishAlertTexts.MissingStart(Localization, SampleRunnerNumber,
            Localization.Get("FinishAlerts.Sample.Runner"), Localization.Get("FinishAlerts.Sample.Group"));
        return PreviewNotificationAsync(FinishAlert.UnknownChip, title, message);
    }

    // The system asks for permission once at most, so an example that cannot be shown says why. No answer within a second
    // means macOS has its question on the screen (the eyes stay usable: the judge may have closed it unanswered).
    private async Task PreviewNotificationAsync(FinishAlert kind, string title, string message)
    {
        var shown = _alerts.PreviewNotificationAsync(kind, title, message);
        if (await Task.WhenAny(shown, Task.Delay(AskingAfter)) != shown)
        {
            NotificationsDenied = false;
            NotificationHint = Localization.Get("FinishAlerts.Asking");
        }

        NotificationsDenied = !await shown;
        NotificationHint = NotificationsDenied
            ? Localization.Get(OperatingSystem.IsMacOS() ? "FinishAlerts.Denied.Mac" : "FinishAlerts.Denied.Windows")
            : null;
    }

    /// <summary>The eye of the flash switch: minimizes the window and flashes its taskbar button.</summary>
    [RelayCommand]
    private void ShowFlash() => _alerts.PreviewAttention();

    private (string Title, string Message) SampleCollectChip()
        => FinishAlertTexts.CollectChip(Localization, SampleRentalChip, SampleRunnerNumber,
            Localization.Get("FinishAlerts.Sample.Runner"), Localization.Get("FinishAlerts.Sample.Group"));

    /// <summary>«▶» of the unknown chip and of the missing start: one sound for both.</summary>
    [RelayCommand]
    private void PreviewUnknownChip() => _alerts.Preview(FinishAlert.UnknownChip);

    [RelayCommand]
    private void Close() => _completion.TrySetResult(true);
}
