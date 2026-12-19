using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.Services;

/// <summary>
/// A background output (online results, the results monitor, the live outputs to come) as an activity in the top-bar
/// block: a localized title, a live status line, the state chip and pause/resume, stop and «go to the page», each
/// delegated to the owner's callback. Its owner (an <see cref="OutputRunner"/> or a page) sets
/// <see cref="State"/> and <see cref="StatusText"/> on the UI thread.
/// </summary>
public sealed partial class OutputActivity : ObservableObject, IBackgroundActivity
{
    private readonly ILocalizationService _localization;
    private readonly string _titleKey;
    private readonly Action _pause;
    private readonly Action _resume;
    private readonly Action _stop;
    private readonly Action _openSettings;
    private readonly bool _canPause;

    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsPaused))]
    [NotifyPropertyChangedFor(nameof(HasProblem))]
    [NotifyPropertyChangedFor(nameof(IsRunningNormally))]
    private BackgroundActivityState _state = BackgroundActivityState.Running;

    public OutputActivity(
        ILocalizationService localization,
        string titleKey,
        Action pause,
        Action resume,
        Action stop,
        Action openSettings,
        bool canPause = true)
    {
        _localization = localization;
        _titleKey = titleKey;
        _pause = pause;
        _resume = resume;
        _stop = stop;
        _openSettings = openSettings;
        _canPause = canPause;

        _localization.PropertyChanged += (_, _) => OnPropertyChanged(nameof(Title));
    }

    public string Title => _localization.Get(_titleKey);

    public bool IsPaused => State == BackgroundActivityState.Paused;

    public bool HasProblem => State == BackgroundActivityState.Failing;

    public bool IsRunningNormally => State == BackgroundActivityState.Running;

    /// <summary>False for an output with nothing to pause (a server: «API для табло» only stops).</summary>
    public bool CanPause => _canPause;
    public bool CanStop => true;
    public bool CanOpenSettings => true;

    [RelayCommand]
    private void TogglePause()
    {
        // Anything that isn't Paused (Running OR Failing) pauses; only a paused activity resumes. Keyed on
        // Paused rather than Running so the pause button still pauses while the activity is in trouble.
        if (State != BackgroundActivityState.Paused)
        {
            _pause();
            State = BackgroundActivityState.Paused;
        }
        else
        {
            _resume();
            State = BackgroundActivityState.Running;
        }
    }

    [RelayCommand]
    private void Stop() => _stop();

    [RelayCommand]
    private void OpenSettings() => _openSettings();
}
