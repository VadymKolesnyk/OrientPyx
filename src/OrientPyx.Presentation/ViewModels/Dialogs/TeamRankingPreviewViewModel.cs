using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Pages;

namespace OrientPyx.Presentation.ViewModels.Dialogs;

/// <summary>
/// «Заліки»: what is about to be written, before it is. «Запропонувати» lists the groups to add to each ranking, every one
/// with a check mark to leave it out; «Скопіювати з дня…» has a day to pick and lists the rankings the day will have.
/// </summary>
public sealed partial class TeamRankingPreviewViewModel : ObservableObject
{
    private readonly TaskCompletionSource<TeamRankingChanges?> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Func<Guid, Task<(TeamRankingChanges Changes, IReadOnlyList<string> Lines)>>? _readDay;
    private readonly string _prefix;
    private TeamRankingChanges _copy = new();

    /// <summary>«Запропонувати».</summary>
    public TeamRankingPreviewViewModel(ILocalizationService localization, IEnumerable<TeamRankingSuggestionItem> suggested)
    {
        Localization = localization;
        _prefix = "TeamRankings.Suggest";
        foreach (var item in suggested)
            Items.Add(item);
    }

    /// <summary>«Скопіювати з дня…»; <paramref name="readDay"/> gives the changes a day brings and their text.</summary>
    public TeamRankingPreviewViewModel(
        ILocalizationService localization, IReadOnlyList<DayOption> days,
        Func<Guid, Task<(TeamRankingChanges Changes, IReadOnlyList<string> Lines)>> readDay)
    {
        Localization = localization;
        _prefix = "TeamRankings.Copy";
        _readDay = readDay;
        Days = days;
        SelectedDay = days.FirstOrDefault();
    }

    public ILocalizationService Localization { get; }

    public string Title => Localization.Get(_prefix + ".Title");

    public string Hint => Localization.Get(_prefix + ".Hint");

    public string ConfirmText => Localization.Get(_prefix + ".Confirm");

    public ObservableCollection<TeamRankingSuggestionItem> Items { get; } = [];

    public IReadOnlyList<DayOption> Days { get; } = [];

    public bool PicksDay => _readDay is not null;

    [ObservableProperty]
    private DayOption? _selectedDay;

    /// <summary>The rankings after the copy, a line each.</summary>
    public ObservableCollection<string> Lines { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ConfirmCommand))]
    private bool _isReading;

    partial void OnSelectedDayChanged(DayOption? value) => ReadDayAsync(value).Forget();

    private async Task ReadDayAsync(DayOption? day)
    {
        if (_readDay is null || day?.Day is not { } picked)
            return;
        IsReading = true;
        var (changes, lines) = await _readDay(picked.Id);
        if (!ReferenceEquals(day, SelectedDay))
            return; // another day was picked meanwhile
        _copy = changes;
        Lines.Clear();
        foreach (var line in lines)
            Lines.Add(line);
        IsReading = false;
    }

    public Task<TeamRankingChanges?> Completion => _completion.Task;

    private bool CanConfirm => !IsReading;

    [RelayCommand(CanExecute = nameof(CanConfirm))]
    private void Confirm() => _completion.TrySetResult(PicksDay
        ? _copy
        : new TeamRankingChanges { Add = Items.Where(i => i.IsOn).Select(i => i.Link).ToList() });

    [RelayCommand]
    private void Cancel() => _completion.TrySetResult(null);
}

/// <summary>One suggested link: «Ч45 ← Ч55».</summary>
public sealed partial class TeamRankingSuggestionItem(TeamRankingLink link, string label) : ObservableObject
{
    public TeamRankingLink Link { get; } = link;

    public string Label { get; } = label;

    [ObservableProperty]
    private bool _isOn = true;
}
