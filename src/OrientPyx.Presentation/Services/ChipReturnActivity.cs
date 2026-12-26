using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// «Здача чіпів» reading chips, as a row of the top-bar activity block: stop it or go to its page. No pause — a paused
/// read-out would still hold the station from the finish.
/// </summary>
public sealed partial class ChipReturnActivity : ObservableObject, IBackgroundActivity
{
    private readonly ILocalizationService _localization;
    private readonly Action _stop;
    private readonly Action _openSettings;

    [ObservableProperty]
    private string _statusText = string.Empty;

    public ChipReturnActivity(ILocalizationService localization, Action stop, Action openSettings)
    {
        _localization = localization;
        _stop = stop;
        _openSettings = openSettings;
        _localization.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Title));
    }

    public string Title => _localization.Get("Activity.ChipReturn.Title");

    public BackgroundActivityState State => BackgroundActivityState.Running;
    public bool IsPaused => false;
    public bool HasProblem => false;
    public bool IsRunningNormally => true;
    public bool CanPause => false;
    public bool CanStop => true;
    public bool CanOpenSettings => true;

    [RelayCommand]
    private void TogglePause()
    {
    }

    [RelayCommand]
    private void Stop() => _stop();

    [RelayCommand]
    private void OpenSettings() => _openSettings();
}
