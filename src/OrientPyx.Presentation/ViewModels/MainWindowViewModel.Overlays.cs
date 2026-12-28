using System.Runtime.CompilerServices;

namespace OrientPyx.Presentation.ViewModels;

/// <summary>
/// Which of the window's overlays — the settings, «Про програму», «Спільна робота», the dialog — lies on top: the one opened
/// last. So the settings opened from the menu cover a dialog on screen (it waits underneath and keeps its state), and a
/// dialog the settings open themselves (their «?», a question) covers the settings.
/// </summary>
public sealed partial class MainWindowViewModel
{
    // Steps of two: the loading overlay takes the odd level right under the top dialog, or over everything.
    private int _topLevel;

    // A dialog gets its level once: one that comes back after another closed lies where it was.
    private readonly ConditionalWeakTable<object, StrongBox<int>> _dialogLevels = [];

    public int SettingsLevel { get; private set; }
    public int AboutLevel { get; private set; }
    public int NetworkLevel { get; private set; }
    public int DialogsLevel { get; private set; }

    /// <summary>Under the dialog on top (it stays clickable while something runs behind it), else over every overlay.</summary>
    public int BusyLevel => _dialogs.IsOpen && !IsDialogCovered ? DialogsLevel - 1 : _topLevel + 1;

    /// <summary>An overlay lies over the open dialog; the dialog takes no keys meanwhile.</summary>
    public bool IsDialogCovered => _dialogs.IsOpen
        && ((IsSettingsOpen && SettingsLevel > DialogsLevel)
            || (IsAboutOpen && AboutLevel > DialogsLevel)
            || (IsNetworkOpen && NetworkLevel > DialogsLevel));

    private int NextLevel() => _topLevel += 2;

    // An overlay was opened (or asked for again): over everything open now.
    private void RaiseSettings()
    {
        SettingsLevel = NextLevel();
        _dialogs.KeepCurrent();
        RaiseLevels();
    }

    partial void OnIsAboutOpenChanged(bool value)
    {
        if (value)
        {
            AboutLevel = NextLevel();
            _dialogs.KeepCurrent();
        }
        RaiseLevels();
    }

    private void OnNetworkOverlayChanged(bool open)
    {
        if (open)
        {
            NetworkLevel = NextLevel();
            _dialogs.KeepCurrent();
        }
        RaiseLevels();
    }

    private void OnDialogChanged()
    {
        if (_dialogs.Current is { } dialog)
            DialogsLevel = _dialogLevels.GetValue(dialog, _ => new StrongBox<int>(NextLevel())).Value;
        RaiseLevels();
    }

    private void RaiseLevels()
    {
        OnPropertyChanged(nameof(SettingsLevel));
        OnPropertyChanged(nameof(AboutLevel));
        OnPropertyChanged(nameof(NetworkLevel));
        OnPropertyChanged(nameof(DialogsLevel));
        OnPropertyChanged(nameof(BusyLevel));
        OnPropertyChanged(nameof(IsDialogCovered));
    }
}
