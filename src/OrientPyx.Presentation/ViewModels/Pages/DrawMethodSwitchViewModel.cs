using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// The tabs at the top of the three pages behind «Старт → Жеребкування» (<see cref="DrawViewModel"/> — by start groups,
/// <see cref="ClassicDrawViewModel"/> — every group on its own, <see cref="MassStartDrawViewModel"/> — one start per group):
/// the menu item opens the tab used last, a tab opens its page. One instance for all; <c>MainWindowViewModel</c> opens the
/// page asked for.
/// </summary>
public sealed partial class DrawMethodSwitchViewModel : ObservableObject
{
    public DrawMethodSwitchViewModel(ILocalizationService localization) => Localization = localization;

    public ILocalizationService Localization { get; }

    /// <summary>The page shown.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(TabIndex))]
    private StartDrawWay _way;

    /// <summary>The tab of <see cref="Way"/> (the tabs stand in the enum's order).</summary>
    public int TabIndex => (int)Way;

    /// <summary>Another tab was picked.</summary>
    public event EventHandler<StartDrawWay>? Requested;

    [RelayCommand]
    private void Show(StartDrawWay way)
    {
        if (Way != way)
            Requested?.Invoke(this, way);
    }
}
