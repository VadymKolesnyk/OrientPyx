using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Dialogs;

/// <summary>Which rows a table action (bulk edit, numbering, chips, statement …) works on.</summary>
public enum ActionScope
{
    /// <summary>Every row the current filter shows.</summary>
    Filter,

    /// <summary>Only the rows the table's selection covers.</summary>
    Selection,
}

/// <summary>What the rows of the table are, for the counts in <see cref="ActionScopeViewModel"/>.</summary>
public enum ActionScopeUnit
{
    Participants,
    Teams,
}

/// <summary>
/// Asked before a table action when several rows are selected: apply it to every row the current filter shows,
/// or only to the selected rows. Both radios name their count; the selection is the default. Completes with the
/// choice, or null on cancel/close. Opened through <see cref="Services.ActionRows"/>.
/// </summary>
public sealed partial class ActionScopeViewModel : ObservableObject
{
    private readonly TaskCompletionSource<ActionScope?> _completion =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    private readonly ActionScopeUnit _unit;

    public ActionScopeViewModel(ILocalizationService localization, ActionScopeUnit unit, int filterCount, int selectionCount)
    {
        Localization = localization;
        _unit = unit;
        FilterCount = filterCount;
        SelectionCount = selectionCount;

        Localization.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(Title));
            OnPropertyChanged(nameof(Message));
            OnPropertyChanged(nameof(FilterLabel));
            OnPropertyChanged(nameof(SelectionLabel));
        };
    }

    public ILocalizationService Localization { get; }

    public int FilterCount { get; }
    public int SelectionCount { get; }

    public string Title => Localization.Get("ActionScope.Title");
    public string Message => Localization.Get("ActionScope.Message");
    public string FilterLabel => string.Format(Localization.Get($"ActionScope.Filter.{_unit}"), FilterCount);
    public string SelectionLabel => string.Format(Localization.Get($"ActionScope.Selection.{_unit}"), SelectionCount);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFilter))]
    private bool _isSelection = true;

    public bool IsFilter
    {
        get => !IsSelection;
        set => IsSelection = !value;
    }

    public Task<ActionScope?> Completion => _completion.Task;

    [RelayCommand]
    private void Confirm() => _completion.TrySetResult(IsSelection ? ActionScope.Selection : ActionScope.Filter);

    [RelayCommand]
    private void Cancel() => _completion.TrySetResult(null);
}
