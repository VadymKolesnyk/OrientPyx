using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.Services.Undo;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// «Змагання → Рогейн → Заліки»: which groups' teams count in which ranking of the session's day. A row per ranking — every
/// rogaine group's own, then the additional ones («Абсолют») —, a column of check marks per group; beside it, the ranking
/// each group's «Очки» are by. Every edit is saved at once and is an undo step.
/// </summary>
public sealed partial class TeamRankingsViewModel : PageViewModelBase
{
    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IBusyService _busy;
    private readonly IDialogService _dialogs;
    private readonly IActivityLog _log;
    private readonly PendingSaves _pendingSaves = new();
    // Saves run one at a time, in the order they were made (a paste sets many cells at once).
    private readonly SemaphoreSlim _saveGate = new(1, 1);
    private TeamRankingsData _data = TeamRankingsData.Empty;
    private bool _syncingDay;

    public TeamRankingsViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IBusyService busy,
        IDialogService dialogs,
        ITableLayoutStore layoutStore,
        IDayLockService dayLock,
        IDataChangeBus bus,
        IWorkspaceMode mode,
        IActivityLog log,
        IUndoHistory undo)
        : base(localization)
    {
        UseDayLock(dayLock);
        UseUndo(undo);
        _editor = editor;
        _session = session;
        _busy = busy;
        _dialogs = dialogs;
        _log = log;
        LayoutStore = layoutStore;

        // Singleton VM: reload on a competition/day change (marshal to UI).
        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() => LoadAsync().Forget());
        ObserveData(bus, session, mode, DataArea.Days, DataArea.Groups, DataArea.GroupDaySettings, DataArea.Relay);
    }

    public ITableLayoutStore LayoutStore { get; }

    public override string NavKey => "Nav.TeamRankings";
    public override string TitleKey => "Page.TeamRankings.Title";
    public override string TextKey => "Page.TeamRankings.Text";

    // Lucide "trophy".
    public override string IconData =>
        "M6 9H4.5a2.5 2.5 0 0 1 0-5H6 M18 9h1.5a2.5 2.5 0 0 0 0-5H18 M4 22h16 M10 14.66V22 M14 14.66V22 M18 2H6v7a6 6 0 0 0 12 0V2Z";

    public ObservableCollection<DayOption> DayOptions { get; } = [];

    [ObservableProperty]
    private DayOption? _selectedDay;

    public bool ShowDaySelector => DayOptions.Count > 1;

    /// <summary>The rankings: the groups' own in the day's order, then the additional ones.</summary>
    public ObservableCollection<TeamRankingRowViewModel> Rows { get; } = [];

    /// <summary>The groups with the ranking their «Очки» are by.</summary>
    public ObservableCollection<TeamRankingPointsRowViewModel> PointsRows { get; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(DeleteRankingCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveUpCommand))]
    [NotifyCanExecuteChangedFor(nameof(MoveDownCommand))]
    private TeamRankingRowViewModel? _selectedRow;

    /// <summary>The day's groups — the columns of check marks.</summary>
    public IReadOnlyList<TeamRankingGroupRow> Groups => _data.Groups;

    /// <summary>The set of groups (or a name) changed; the view rebuilds its columns.</summary>
    public event EventHandler? ColumnsChanged;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasGroups))]
    private bool _isEmpty = true;

    public bool HasGroups => !IsEmpty;

    /// <inheritdoc />
    protected override async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        await _pendingSaves.WaitAsync();
        await LoadCoreAsync();
    }

    // ── Undo (Ctrl+Z / Ctrl+Y): one history per day — the day the page shows is the session's.

    /// <inheritdoc />
    public override Guid? UndoDayId => _session.CurrentDay?.Id;

    /// <inheritdoc />
    public override Task FlushPendingWritesAsync() => _pendingSaves.WaitAsync();

    public Task LoadAsync() => LoadCoreAsync();

    private async Task LoadCoreAsync()
    {
        var hasDay = _session.CurrentDay is not null;
        var (days, data) = await _busy.RunAsync(async () =>
            (await _editor.GetDaysAsync(), hasDay ? await _editor.GetTeamRankingsAsync() : TeamRankingsData.Empty));

        _syncingDay = true;
        try
        {
            // Keep the DayOption instances while the day set is the same, so the picker's SelectedItem stays valid.
            if (DayOptions.Count != days.Count || DayOptions.Where((o, i) => o.Number != days[i].Number).Any())
            {
                DayOptions.Clear();
                foreach (var day in days)
                    DayOptions.Add(new DayOption(day, Localization));
            }
            else
                DayOption.SyncAll(DayOptions, days);
            SelectedDay = DayOptions.FirstOrDefault(o => o.Number == _session.CurrentDay?.Number) ?? DayOptions.FirstOrDefault();
        }
        finally
        {
            _syncingDay = false;
        }
        OnPropertyChanged(nameof(ShowDaySelector));
        RefreshDayLock();
        Show(data);
        CopyFromDayCommand.NotifyCanExecuteChanged();
    }

    private void Show(TeamRankingsData data)
    {
        var columnsChanged = !data.Groups.Select(g => (g.GroupId, g.Name)).SequenceEqual(_data.Groups.Select(g => (g.GroupId, g.Name)));
        _data = data;
        if (columnsChanged)
        {
            // The rows have a cell per group: new columns, new rows.
            Rows.Clear();
            OnPropertyChanged(nameof(Groups));
            ColumnsChanged?.Invoke(this, EventArgs.Empty);
        }
        RowSync.Sync(Rows, data.Rankings,
            itemKey: r => r.Key,
            rowKey: r => r.Key,
            create: r => new TeamRankingRowViewModel(r, data.Groups, Localization, OnCellChanged, OnNameChanged),
            update: (row, r) => row.Apply(r, data.Groups));
        RowSync.Sync(PointsRows, data.Groups,
            itemKey: g => g.GroupId,
            rowKey: r => r.GroupId,
            create: g => new TeamRankingPointsRowViewModel(g, data, OnPointsPicked),
            update: (row, g) => row.Apply(g, data));
        IsEmpty = data.Groups.Count == 0;
        DeleteRankingCommand.NotifyCanExecuteChanged();
        MoveUpCommand.NotifyCanExecuteChanged();
        MoveDownCommand.NotifyCanExecuteChanged();
    }

    partial void OnSelectedDayChanged(DayOption? value)
    {
        if (_syncingDay || value?.Day is null || _session.CurrentDay?.Number == value.Number)
            return;
        SwitchDayAsync(value.Day).Forget();
    }

    // The edits still being saved land first, on the day they were made on (with their undo step).
    private async Task SwitchDayAsync(EventDay day)
    {
        await _pendingSaves.WaitAsync();
        await _busy.RunAsync(() => _session.SetCurrentDayAsync(day));
    }

    private void OnCellChanged(TeamRankingRowViewModel row, TeamRankingCellViewModel cell)
    {
        if (IsDayLocked)
            return;
        var link = new TeamRankingLink(row.Key, cell.GroupId);
        Save(row.Name + " ← " + cell.GroupName,
            cell.IsOn ? new TeamRankingChanges { Add = [link] } : new TeamRankingChanges { Remove = [link] });
    }

    private void OnPointsPicked(TeamRankingPointsRowViewModel row, TeamRankingKey ranking)
    {
        if (!IsDayLocked)
            Save(UndoLabel("TeamRankings.Col.Points", row.Name), new TeamRankingChanges { Points = [new TeamRankingLink(ranking, row.GroupId)] });
    }

    private void Save(string label, TeamRankingChanges changes)
    {
        var step = CaptureUndo(label);
        _pendingSaves.Track(SaveAsync(() => RunUndoAsync(step, () => _editor.ChangeTeamRankingsAsync(changes))));
    }

    private async Task SaveAsync(Func<Task> write)
    {
        await _saveGate.WaitAsync();
        try
        {
            await write();
        }
        catch (DayLockedException)
        {
        }
        catch (Exception ex)
        {
            _log.Error("TeamRankings.Save", ex);
        }
        finally
        {
            _saveGate.Release();
            // Our own write skips the change bus: the counts, the red cells and the rankings to pick follow a re-read.
            RequestReload();
        }
    }

    // An additional ranking's name: a blank one or one the day already has is refused, and the row shows the stored one.
    private void OnNameChanged(TeamRankingRowViewModel row)
    {
        if (IsDayLocked)
            return;
        var step = CaptureUndo(UndoLabel("TeamRankings.Col.Name", row.StoredName));
        var (id, name) = (row.Key.Id, row.Name);
        _pendingSaves.Track(SaveAsync(async () =>
        {
            var result = await RunUndoAsync(step, () => _editor.SaveTeamRankingNameAsync(id, name));
            if (result == TeamRankingNameResult.Saved)
                return;
            row.RevertName();
            if (result == TeamRankingNameResult.Taken)
                ShowNameTakenAsync(name).Forget();
        }));
    }

    private Task ShowNameTakenAsync(string name) => _dialogs.ConfirmAsync(new ConfirmDialogViewModel(Localization,
        titleKey: "TeamRankings.NameTaken.Title", messageKey: "TeamRankings.NameTaken.Message", confirmKey: "Common.Ok")
    {
        IsMessage = true, MessageArgs = [name.Trim()]
    });

    /// <summary>«Додати залік»: an additional ranking «Абсолют» («Абсолют 2»…) with no groups yet; its name is edited in
    /// the table.</summary>
    [RelayCommand]
    private async Task AddRankingAsync()
    {
        if (!await EnsureDayEditableAsync())
            return;
        await _pendingSaves.WaitAsync();
        var name = Localization.Get("TeamRankings.NewName");
        var id = Guid.NewGuid();
        var step = CaptureUndoAction(Localization.Get("TeamRankings.Add"));
        await RunUndoAsync(step, () => _busy.RunAsync(async () =>
        {
            for (var n = 1; n < 100; n++)
                if (await _editor.SaveTeamRankingNameAsync(id, n == 1 ? name : $"{name} {n}") == TeamRankingNameResult.Saved)
                    return;
        }));
        await LoadCoreAsync();
        SelectedRow = Rows.FirstOrDefault(r => r.Key.RankingId == id) ?? SelectedRow;
        ShowAddedRow(SelectedRow);
    }

    private bool CanDelete => SelectedRow?.CanDelete == true;

    [RelayCommand(CanExecute = nameof(CanDelete))]
    private Task DeleteRankingAsync() => DeleteAsync(SelectedRow, skipConfirm: false);

    /// <summary>Deletes an additional ranking; a group's own cannot be deleted.</summary>
    public async Task DeleteAsync(TeamRankingRowViewModel? row, bool skipConfirm)
    {
        if (row is not { CanDelete: true } || !await EnsureDayEditableAsync())
            return;
        if (!skipConfirm && !await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(Localization,
                titleKey: "TeamRankings.Delete.Title", messageKey: "TeamRankings.Delete.Message") { MessageArgs = [row.StoredName] }))
        {
            RequestGridFocus();
            return;
        }
        await ApplyAsync(string.Format(Localization.Get("Undo.Label.DeleteRow"), row.StoredName),
            new TeamRankingChanges { Delete = [row.Key.Id] });
        RequestGridFocus();
    }

    private bool CanMoveUp => CanMove(-1);

    private bool CanMoveDown => CanMove(1);

    // Only the additional rankings move, among themselves: the groups' order is «Групи»'s.
    private bool CanMove(int offset)
    {
        var additional = Rows.Where(r => r.CanDelete).ToList();
        var index = SelectedRow is { CanDelete: true } row ? additional.IndexOf(row) : -1;
        return index >= 0 && index + offset >= 0 && index + offset < additional.Count;
    }

    [RelayCommand(CanExecute = nameof(CanMoveUp))]
    private Task MoveUpAsync() => MoveAsync(-1);

    [RelayCommand(CanExecute = nameof(CanMoveDown))]
    private Task MoveDownAsync() => MoveAsync(1);

    private async Task MoveAsync(int offset)
    {
        if (SelectedRow is not { CanDelete: true } row || !await EnsureDayEditableAsync())
            return;
        await _pendingSaves.WaitAsync();
        var step = CaptureUndoAction(UndoLabel("TeamRankings.Order", row.StoredName));
        await RunUndoAsync(step, () => _busy.RunAsync(() => _editor.MoveTeamRankingAsync(row.Key.Id, offset)));
        await LoadCoreAsync();
        SelectedRow = Rows.FirstOrDefault(r => r.Key == row.Key);
    }

    /// <summary>«Запропонувати»: the links the groups' names call for, shown before they are written.</summary>
    [RelayCommand]
    private async Task SuggestAsync()
    {
        if (!await EnsureDayEditableAsync())
            return;
        await _pendingSaves.WaitAsync();
        await LoadCoreAsync();
        var data = _data;
        var names = data.Groups.ToDictionary(g => g.GroupId, g => g.Name);
        var fresh = TeamRankingSuggestion.For(data.Groups)
            .Where(l => data.Rankings.FirstOrDefault(r => r.Key == l.Ranking)?.Lists(l.GroupId) != true)
            .ToList();
        if (fresh.Count == 0)
        {
            await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(Localization,
                titleKey: "TeamRankings.Suggest.Title", messageKey: "TeamRankings.Suggest.None", confirmKey: "Common.Ok") { IsMessage = true });
            return;
        }
        var changes = await _dialogs.ShowTeamRankingPreviewAsync(new TeamRankingPreviewViewModel(Localization,
            fresh.Select(l => new TeamRankingSuggestionItem(l, string.Format(CultureInfo.CurrentCulture,
                Localization.Get("TeamRankings.Suggest.Item"), names[l.Ranking.Id], names[l.GroupId])))));
        if (changes is { IsEmpty: false })
            await ApplyAsync(Localization.Get("TeamRankings.Suggest"), changes);
    }

    private bool CanCopyFromDay => DayOptions.Count > 1;

    /// <summary>«Скопіювати з дня…»: the current day gets another day's rankings.</summary>
    [RelayCommand(CanExecute = nameof(CanCopyFromDay))]
    private async Task CopyFromDayAsync()
    {
        if (!await EnsureDayEditableAsync())
            return;
        await _pendingSaves.WaitAsync();
        var days = DayOptions.Where(o => o.Number != _session.CurrentDay?.Number).ToList();
        var changes = await _dialogs.ShowTeamRankingPreviewAsync(new TeamRankingPreviewViewModel(Localization, days, async dayId =>
        {
            var copy = await _editor.CopyTeamRankingsFromDayAsync(dayId);
            return (copy, Describe(copy));
        }));
        if (changes is { IsEmpty: false })
            await ApplyAsync(Localization.Get("TeamRankings.Copy"), changes);
    }

    // The rankings the day will have after the copy: «Ч45: Ч45, Ч55», then the ones that go: «Старий — буде видалено».
    private IReadOnlyList<string> Describe(TeamRankingChanges copy)
    {
        var data = _data;
        var lines = new List<string>();
        var save = copy.Save.ToDictionary(r => TeamRankingKey.Additional(r.Id), r => r.Name);
        var keys = data.Rankings.Select(r => r.Key).Where(k => k.RankingId is not { } id || !copy.Delete.Contains(id))
            .Concat(save.Keys).Distinct().ToList();
        foreach (var key in keys)
        {
            var ranking = data.Rankings.FirstOrDefault(r => r.Key == key);
            var members = data.Groups.Where(g =>
                copy.Add.Contains(new TeamRankingLink(key, g.GroupId))
                || (ranking?.Lists(g.GroupId) == true && !copy.Remove.Contains(new TeamRankingLink(key, g.GroupId))));
            lines.Add($"{save.GetValueOrDefault(key) ?? ranking?.Name}: {string.Join(", ", members.Select(g => g.Name))}");
        }
        lines.AddRange(data.Rankings.Where(r => r.Key.RankingId is { } id && copy.Delete.Contains(id))
            .Select(r => string.Format(CultureInfo.CurrentCulture, Localization.Get("TeamRankings.Copy.Deleted"), r.Name)));
        return lines;
    }

    private async Task ApplyAsync(string label, TeamRankingChanges changes)
    {
        await _pendingSaves.WaitAsync();
        var step = CaptureUndoAction(label);
        await RunUndoAsync(step, () => _busy.RunAsync(() => _editor.ChangeTeamRankingsAsync(changes)));
        await LoadCoreAsync();
    }
}

/// <summary>One ranking: its name and a check mark per group.</summary>
public sealed partial class TeamRankingRowViewModel : ObservableObject
{
    private readonly Action<TeamRankingRowViewModel, TeamRankingCellViewModel> _cellChanged;
    private readonly Action<TeamRankingRowViewModel> _nameChanged;
    private bool _applying;

    public TeamRankingRowViewModel(
        TeamRankingInfo ranking, IReadOnlyList<TeamRankingGroupRow> groups, ILocalizationService localization,
        Action<TeamRankingRowViewModel, TeamRankingCellViewModel> cellChanged, Action<TeamRankingRowViewModel> nameChanged)
    {
        _cellChanged = cellChanged;
        _nameChanged = nameChanged;
        Key = ranking.Key;
        Cells = groups.Select(g => new TeamRankingCellViewModel(g, isOwn: g.GroupId == ranking.Key.GroupId, localization, OnCell)).ToList();
        Apply(ranking, groups);
    }

    public TeamRankingKey Key { get; }

    public IReadOnlyList<TeamRankingCellViewModel> Cells { get; }

    public string StoredName { get; private set; } = string.Empty;

    [ObservableProperty]
    private string _name = string.Empty;

    /// <summary>Teams that count in the ranking.</summary>
    [ObservableProperty]
    private int _teamCount;

    /// <summary>An additional ranking: renamed, moved and deleted here (the table hides the delete button otherwise).</summary>
    public bool CanDelete => Key.RankingId is not null;

    public void Apply(TeamRankingInfo ranking, IReadOnlyList<TeamRankingGroupRow> groups)
    {
        _applying = true;
        StoredName = ranking.Name;
        Name = ranking.Name;
        TeamCount = groups.Where(g => ranking.GroupIds.Contains(g.GroupId)).Sum(g => g.TeamCount);
        foreach (var cell in Cells)
            cell.Apply(ranking.Lists(cell.GroupId), ranking.Rejected.GetValueOrDefault(cell.GroupId));
        _applying = false;
    }

    public void RevertName()
    {
        _applying = true;
        Name = StoredName;
        _applying = false;
    }

    partial void OnNameChanged(string value)
    {
        if (_applying || value == StoredName)
            return;
        if (CanDelete)
            _nameChanged(this);
        else
            RevertName();
    }

    private void OnCell(TeamRankingCellViewModel cell) => _cellChanged(this, cell);
}

/// <summary>One check mark: the group's teams count in the row's ranking.</summary>
public sealed partial class TeamRankingCellViewModel(
    TeamRankingGroupRow group, bool isOwn, ILocalizationService localization, Action<TeamRankingCellViewModel> changed) : ObservableObject
{
    private bool _applying;

    public Guid GroupId => group.GroupId;

    public string GroupName => group.Name;

    /// <summary>A group always counts in its own ranking.</summary>
    public bool CanEdit => !isOwn;

    [ObservableProperty]
    private bool _isOn;

    /// <summary>Marked, but the group ran under other conditions: its teams do not count (a red cell).</summary>
    [ObservableProperty]
    private bool _isRejected;

    [ObservableProperty]
    private string? _reason;

    public void Apply(bool isOn, TeamRankingMismatch mismatch)
    {
        _applying = true;
        IsOn = isOn;
        IsRejected = mismatch != TeamRankingMismatch.None;
        Reason = IsRejected
            ? string.Format(CultureInfo.CurrentCulture, localization.Get("TeamRankings.Mismatch"), string.Join(", ",
                Enum.GetValues<TeamRankingMismatch>().Where(m => m != TeamRankingMismatch.None && mismatch.HasFlag(m))
                    .Select(m => localization.Get($"TeamRankings.Mismatch.{m}"))))
            : null;
        _applying = false;
    }

    partial void OnIsOnChanged(bool value)
    {
        if (_applying)
            return;
        if (CanEdit)
            changed(this);
        else if (!value)
            IsOn = true; // pasted over
    }
}

/// <summary>A ranking to choose for a group's «Очки».</summary>
public sealed record TeamRankingOption(TeamRankingKey Key, string Label);

/// <summary>One group's «Очки за заліком».</summary>
public sealed partial class TeamRankingPointsRowViewModel : ObservableObject
{
    private readonly Action<TeamRankingPointsRowViewModel, TeamRankingKey> _picked;
    private bool _applying;

    public TeamRankingPointsRowViewModel(
        TeamRankingGroupRow group, TeamRankingsData data, Action<TeamRankingPointsRowViewModel, TeamRankingKey> picked)
    {
        _picked = picked;
        GroupId = group.GroupId;
        Apply(group, data);
    }

    public Guid GroupId { get; }

    [ObservableProperty]
    private string _name = string.Empty;

    /// <summary>The group's own ranking and every other its teams count in.</summary>
    [ObservableProperty]
    private IReadOnlyList<TeamRankingOption> _options = [];

    [ObservableProperty]
    private TeamRankingOption? _selected;

    public void Apply(TeamRankingGroupRow group, TeamRankingsData data)
    {
        _applying = true;
        Name = group.Name;
        var options = data.Rankings.Where(r => r.GroupIds.Contains(GroupId))
            .OrderByDescending(r => r.Key.GroupId == GroupId)
            .Select(r => new TeamRankingOption(r.Key, r.Name)).ToList();
        // The same list keeps its objects: the combo finds its selection among them.
        if (!options.SequenceEqual(Options))
            Options = options;
        var chosen = data.PointsRanking.TryGetValue(GroupId, out var key) ? key : TeamRankingKey.OfGroup(GroupId);
        Selected = Options.FirstOrDefault(o => o.Key == chosen) ?? Options.FirstOrDefault();
        _applying = false;
    }

    partial void OnSelectedChanged(TeamRankingOption? value)
    {
        if (!_applying && value is not null)
            _picked(this, value.Key);
    }
}
