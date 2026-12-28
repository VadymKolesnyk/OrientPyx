using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// «Класичне жеребкування»: the simple, table-based start draw. Unlike the lane-based draw page
/// (<see cref="DrawViewModel"/>), every group is one row drawn independently — a "take part" checkbox, its
/// own first-competitor start time and interval, and a computed first-free-minute column. The same
/// "not consecutive" separation dropdown and a draw button run the draw only for the checked groups and
/// write the resulting start times straight onto the day's participants (ParticipantDay.StartTime).
/// </summary>
public sealed partial class ClassicDrawViewModel : PageViewModelBase
{
    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IStartDrawService _draw;
    private readonly IBusyService _busy;
    private readonly IDialogService _dialogs;
    private readonly IStartOrderFlow _startOrder;

    // Guards SelectedDay sync during LoadAsync so the setter doesn't trigger a reload mid-load.
    private bool _syncingDay;

    // Default start/interval seeded onto each new row.
    private const string DefaultStart = "11:00:00";
    private const string DefaultInterval = "00:01:00";

    // Suppresses the auto-save while the table is being (re)filled from the database — otherwise every
    // row assignment during a load would write the half-restored state straight back.
    private bool _loading;

    // The day the current rows/settings belong to; what the auto-save writes to.
    private Guid? _settingsDayId;

    // What seeding / handicap rows are built on (the earlier days' results); reread when the strip changes.
    private DrawStandings _standings = DrawStandings.Empty;
    private int _standingsGeneration;

    // The «Спосіб» choices shared by every row.
    private readonly List<LabeledOption<DrawMethod>> _methodOptions;

    public ClassicDrawViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IStartDrawService draw,
        IBusyService busy,
        IDialogService dialogs,
        ITableLayoutStore layoutStore,
        IDayLockService dayLock,
        IDataChangeBus bus,
        IWorkspaceMode mode,
        DrawMethodSwitchViewModel methodSwitch,
        IStartOrderFlow startOrder)
        : base(localization)
    {
        MethodSwitch = methodSwitch;
        _startOrder = startOrder;
        UseDayLock(dayLock);
        LayoutStore = layoutStore;
        _editor = editor;
        _session = session;
        _draw = draw;
        _busy = busy;
        _dialogs = dialogs;

        SeparationOptions =
        [
            new DrawSeparationOption(DrawSeparationField.None, localization),
            new DrawSeparationOption(DrawSeparationField.Region, localization),
            new DrawSeparationOption(DrawSeparationField.Club, localization),
            new DrawSeparationOption(DrawSeparationField.Team, localization),
        ];
        _selectedSeparation = SeparationOptions.First(o => o.Value == DrawSeparationField.Club);
        _methodOptions =
        [
            new(DrawMethod.Draw, "ClassicDraw.Method.Draw", localization),
            new(DrawMethod.Seeded, "ClassicDraw.Method.Seeded", localization),
            new(DrawMethod.Pursuit, "ClassicDraw.Method.Pursuit", localization),
        ];
        Seeding = new DrawSeedingViewModel(localization);
        Seeding.Changed += OnSeedingChanged;
        Localization.PropertyChanged += (_, _) => OnPropertyChanged(nameof(PreviousDaysHint));

        // Singleton VM: reload the day list + groups on a competition/day change (marshal to UI).
        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() => LoadAsync().Forget());
        // Live data (another station's writes) — see ReloadAsync.
        ObserveData(bus, session, mode,
            DataArea.Participants, DataArea.ParticipantDays, DataArea.Groups, DataArea.GroupDaySettings, DataArea.Days, DataArea.Settings, DataArea.Relay);
    }

    /// <summary>Per-competition table-view store; persists this page's table column order/width/visibility.</summary>
    public ITableLayoutStore LayoutStore { get; }

    /// <summary>The «Спосіб» switch shared by the two draw pages.</summary>
    public DrawMethodSwitchViewModel MethodSwitch { get; }

    public override string NavKey => "Nav.ClassicDraw";
    public override string TitleKey => "Page.ClassicDraw.Title";
    public override string TextKey => "Page.ClassicDraw.Text";

    // Lucide "list".
    public override string IconData =>
        "M3 5h18 M3 12h18 M3 19h18";

    // ── Day picker (does NOT touch the session)

    public ObservableCollection<DayOption> DayOptions { get; } = [];

    [ObservableProperty]
    private DayOption? _selectedDay;

    public bool ShowDaySelector => DayOptions.Count > 1;

    // ── Draw controls

    public ObservableCollection<DrawSeparationOption> SeparationOptions { get; }

    [ObservableProperty]
    private DrawSeparationOption _selectedSeparation;

    /// <summary>«Враховувати попередні дні» — see <see cref="DrawViewModel.ConsiderPreviousDays"/>.</summary>
    [ObservableProperty]
    private bool _considerPreviousDays = true;

    /// <summary>True when some member of the loaded day has a start position on an earlier day.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviousDaysHint))]
    private bool _hasPreviousDays;

    /// <summary>Tooltip of the checkbox: what it does, or why it is disabled.</summary>
    public string PreviousDaysHint
        => Localization.Get(HasPreviousDays ? "Draw.PreviousDays.Hint" : "Draw.PreviousDays.None");

    public ObservableCollection<ClassicDrawGroupRowViewModel> Groups { get; } = [];

    /// <summary>The «Посів і гандикап» strip (shown while some group seeds or runs a handicap).</summary>
    public DrawSeedingViewModel Seeding { get; }

    [ObservableProperty]
    private bool _showSeedingCard;

    /// <summary>The drawn result rows, ordered by start time; populated by <see cref="RunDrawCommand"/>.</summary>
    public ObservableCollection<DrawResultRowViewModel> Results { get; } = [];

    public bool HasResults => Results.Count > 0;

    /// <summary>Status line under the action buttons (e.g. "Збережено 42 старти").</summary>
    [ObservableProperty]
    private string _statusMessage = string.Empty;

    /// <inheritdoc />
    /// <remarks>
    /// Re-reads the day's groups and members (another station may have added runners). Skipped while a draw is
    /// on screen: reloading clears the results, and an unapplied draw is the operator's work in progress.
    /// </remarks>
    protected override Task ReloadAsync(CancellationToken cancellationToken = default)
        => HasResults ? Task.CompletedTask : ReloadGroupsAsync();

    /// <summary>«Аналіз старту» of the day shown: who starts one right after the other, and the order by hand.</summary>
    [RelayCommand]
    private async Task AnalyseStartAsync()
    {
        if (SelectedDay?.Day is not { } day || !await EnsureDayEditableAsync())
            return;
        if (await _startOrder.RunAsync(day.Id) is { } changed)
            DrawResultRowViewModel.Apply(Results, changed);
    }

    public async Task LoadAsync()
    {
        var days = await _busy.RunAsync(() => _editor.GetDaysAsync());

        _syncingDay = true;
        try
        {
            DayOptions.Clear();
            foreach (var day in days)
                DayOptions.Add(new DayOption(day, Localization));

            var current = _session.CurrentDay?.Number;
            SelectedDay = DayOptions.FirstOrDefault(o => o.Number == current) ?? DayOptions.FirstOrDefault();
        }
        finally
        {
            _syncingDay = false;
        }
        OnPropertyChanged(nameof(ShowDaySelector));
        RefreshDayLock();

        await ReloadGroupsAsync();
    }

    // Driven by the day ComboBox. The chosen day becomes the session's day, so the other day-scoped pages open
    // on it too; the switch re-raises SessionChanged → LoadAsync, whose _syncingDay reassignment skips this.
    partial void OnSelectedDayChanged(DayOption? value)
    {
        if (_syncingDay || value?.Day is null)
            return;
        if (_session.CurrentDay?.Number == value.Number)
        {
            _ = ReloadGroupsAsync();
            return;
        }
        _busy.RunAsync(() => _session.SetCurrentDayAsync(value.Day)).Forget();
    }

    // Loads the selected day's groups + members into the table. When the day has saved settings (the values
    // last entered here) each group's checkbox/start/interval is restored from them, and so is the separation;
    // a group with nothing stored (or a day with no settings at all) falls back to the defaults — checked when
    // it has members, unchecked when empty. Clears any prior draw.
    private async Task ReloadGroupsAsync()
    {
        ClearGroups();

        if (SelectedDay?.Day is not { } day)
        {
            _settingsDayId = null;
            ClearResults();
            return;
        }

        var data = await _busy.RunAsync(() => _editor.GetDrawPrepDataAsync(day.Id));
        var saved = await _busy.RunAsync(() => _editor.GetDrawSettingsAsync(day.Id, DrawSettingsKind.Classic));
        var numberFields = (await _busy.RunAsync(() => _editor.GetCustomFieldsAsync()))
            .Where(f => f.Kind == CustomFieldKind.Number).ToList();
        var savedRows = saved?.Rows.GroupBy(r => r.GroupId).ToDictionary(g => g.Key, g => g.First());

        _loading = true;
        try
        {
            _settingsDayId = day.Id;
            HasPreviousDays = data.Groups.Any(g => g.Members.Any(m => m.History.Count > 0));
            Seeding.Load(saved?.Seeding ?? new SeedingSettings(), saved?.Pursuit ?? new PursuitSettings(),
                DayOptions.Where(o => o.Day is not null && o.Day.Number < day.Number).Select(o => o.Day!),
                numberFields);

            if (saved is not null)
            {
                SelectedSeparation = SeparationOptions.FirstOrDefault(o => o.Value == saved.Separation)
                                     ?? SelectedSeparation;
                ConsiderPreviousDays = saved.ConsiderPreviousDays;
            }

            foreach (var group in data.Groups)
            {
                ClassicDrawGroupRowViewModel row;
                if (savedRows is not null && savedRows.TryGetValue(group.GroupId, out var stored))
                {
                    row = new ClassicDrawGroupRowViewModel(
                        group, stored.Start, stored.Interval, _methodOptions, Localization.Get("ClassicDraw.Method.TeamOnly"))
                    {
                        Selected = stored.Selected,
                    };
                    row.SelectedMethod = _methodOptions.First(o => o.Value == stored.Method);
                }
                else
                {
                    row = new ClassicDrawGroupRowViewModel(
                        group, DefaultStart, DefaultInterval, _methodOptions, Localization.Get("ClassicDraw.Method.TeamOnly"))
                    {
                        Selected = group.Members.Count > 0,
                    };
                }

                row.FreeMinuteChanged += () => RecomputeFreeMinute(row);
                row.SettingsChanged += SaveSettings;
                row.MethodChanged += OnMethodChanged;
                RecomputeFreeMinute(row);
                Groups.Add(row);
            }
        }
        finally
        {
            _loading = false;
        }

        ClearResults();
        UpdateSeedingCard();
        await RefreshStandingsAsync();
    }

    // Shows the strip's seeding / handicap fields for the methods the rows use.
    private void UpdateSeedingCard()
    {
        var seeds = Groups.Any(g => g.Method == DrawMethod.Seeded);
        var pursuit = Groups.Any(g => g.Method == DrawMethod.Pursuit);
        Seeding.ShowSeeding = seeds;
        Seeding.ShowPursuit = pursuit;
        ShowSeedingCard = seeds || pursuit;
    }

    private void OnMethodChanged()
    {
        UpdateSeedingCard();
        RefreshStandingsAsync().Forget();
    }

    private void OnSeedingChanged()
    {
        SaveSettings();
        RefreshStandingsAsync().Forget();
    }

    // Rereads the earlier days' results the seeding / handicap needs (only while some row uses them) and refreshes the
    // rows' first free minute. A newer call wins over one still in flight.
    private async Task RefreshStandingsAsync()
    {
        var generation = ++_standingsGeneration;
        if (_loading || _settingsDayId is not { } dayId || !ShowSeedingCard)
        {
            _standings = DrawStandings.Empty;
            RecomputeAllFreeMinutes();
            return;
        }

        var standings = await _editor.GetDrawStandingsAsync(dayId, Seeding.CheckedDayIds, Seeding.FieldKey);
        if (generation != _standingsGeneration)
            return;
        _standings = standings;
        RecomputeAllFreeMinutes();
    }

    private void RecomputeAllFreeMinutes()
    {
        foreach (var row in Groups)
            RecomputeFreeMinute(row);
    }

    // Writes the current table state onto the day so reopening the page restores it. Skipped while a load is
    // in progress (a load assigns the very properties that trigger this) and when no day is selected.
    private void SaveSettings()
    {
        if (_loading || _settingsDayId is not { } dayId)
            return;

        var settings = new DrawSettings
        {
            Separation = SelectedSeparation.Value,
            ConsiderPreviousDays = ConsiderPreviousDays,
            Seeding = Seeding.ToSeedingSettings(),
            Pursuit = Seeding.ToPursuitSettings(),
            Rows = Groups
                .Select(g => new DrawGroupRowSettings
                {
                    GroupId = g.GroupId,
                    Selected = g.Selected,
                    Start = g.Start,
                    Interval = g.Interval,
                    Method = g.Method,
                })
                .ToList(),
        };

        // Fire-and-forget: the settings are a convenience, a failed write must not block the page.
        _ = _editor.SaveDrawSettingsAsync(dayId, DrawSettingsKind.Classic, settings);
    }

    partial void OnSelectedSeparationChanged(DrawSeparationOption value) => SaveSettings();

    partial void OnConsiderPreviousDaysChanged(bool value) => SaveSettings();

    // Computes a row's first free start minute: group start + members × interval. Blank when either the
    // start or interval can't be parsed, or the group has no members.
    private void RecomputeFreeMinute(ClassicDrawGroupRowViewModel row)
    {
        if (row.MemberCount == 0 ||
            !StartTimeFormat.TryParse(row.Start, out var startOpt) || startOpt is not { } start ||
            !StartTimeFormat.TryParse(row.Interval, out var intervalOpt) || intervalOpt is not { } interval)
        {
            row.FreeMinute = string.Empty;
            return;
        }

        if (row.Method == DrawMethod.Pursuit && Seeding.TryPursuitOptions() is { } options)
        {
            var totals = DrawRatings.Totals(row.Group, _standings, Seeding.CheckedDayIds, options.Basis);
            var plan = PursuitDraw.MakePlan(row.Group.Members, totals, options);
            row.FreeMinute = PursuitDraw.FirstFree(plan, options, start, interval) is { } f
                ? StartTimeFormat.Format(f)
                : string.Empty;
            return;
        }

        var free = start + TimeSpan.FromTicks(interval.Ticks * row.MemberCount);
        row.FreeMinute = StartTimeFormat.Format(free);
    }

    // ── Commands

    /// <summary>Checks every group row (selects all for the draw).</summary>
    [RelayCommand]
    private void SelectAll() => SetAllSelected(true);

    /// <summary>Unchecks every group row (selects none).</summary>
    [RelayCommand]
    private void SelectNone() => SetAllSelected(false);

    // Toggles every row at once, persisting the table only once at the end rather than per row.
    private void SetAllSelected(bool selected)
    {
        _loading = true;
        try
        {
            foreach (var row in Groups)
                row.Selected = selected;
        }
        finally
        {
            _loading = false;
        }
        SaveSettings();
    }

    /// <summary>
    /// Runs the draw for the checked groups and writes the resulting start times onto the day's participants
    /// (ParticipantDay.StartTime). Asks for confirmation first, since this overwrites the start time of every
    /// participant in the selected groups.
    /// </summary>
    [RelayCommand]
    private async Task RunDrawAsync()
    {
        StatusMessage = string.Empty;

        if (!await EnsureDayEditableAsync())
            return;

        var selected = Groups.Where(g => g.Selected).ToList();
        if (selected.Count == 0)
        {
            StatusMessage = Localization.Get("ClassicDraw.Error.NoGroups");
            return;
        }

        // Seeding / handicap rows are built on the earlier days' results, read fresh for the run.
        var pursuit = Seeding.TryPursuitOptions();
        if (selected.Any(g => g.Method == DrawMethod.Pursuit) && pursuit is null)
        {
            StatusMessage = Localization.Get("ClassicDraw.Error.Pursuit");
            return;
        }
        var standings = DrawStandings.Empty;
        if (selected.Any(g => g.Method != DrawMethod.Draw) && _settingsDayId is { } standingsDay)
            standings = await _busy.RunAsync(() =>
                _editor.GetDrawStandingsAsync(standingsDay, Seeding.CheckedDayIds, Seeding.FieldKey));
        _standings = standings;
        _labels.Clear();

        // Validate every selected group's start/interval before asking to confirm.
        var classicGroups = new List<ClassicDrawGroup>(selected.Count);
        foreach (var row in selected)
        {
            if (!StartTimeFormat.TryParse(row.Start, out var startOpt) || startOpt is not { } start)
            {
                StatusMessage = string.Format(Localization.Get("ClassicDraw.Error.Start"), row.Name);
                return;
            }
            if (!StartTimeFormat.TryParse(row.Interval, out var intervalOpt) || intervalOpt is not { } interval)
            {
                StatusMessage = string.Format(Localization.Get("ClassicDraw.Error.Interval"), row.Name);
                return;
            }
            classicGroups.Add(PrepareGroup(row, start, interval, standings, pursuit));
        }

        if (_settingsDayId is not { } drawDay
            || await DrawRunQuestion.AskAsync(_dialogs, Localization, _editor, _busy, drawDay, "ClassicDraw.Run.ConfirmMessage") is not { } answer)
            return;

        BuildResults(classicGroups, answer.Missing);

        if (Results.Count == 0)
        {
            StatusMessage = Localization.Get("Draw.Error.NoDraw");
            return;
        }

        var assignments = Results
            .Select(r => new DrawStartAssignment(r.LinkId, r.StartTime, r.HandicapGap))
            .ToList();

        var saved = await _busy.RunAsync(() => _editor.SaveDrawStartTimesAsync(assignments));
        StatusMessage = string.Format(Localization.Get("Draw.Saved"), saved);
    }

    // Runs the classic draw for the supplied groups and fills the result table (ordered by start time).
    // rerun = only the runners without a start time, each group going on after its last start; a handicap group keeps its
    // computed starts (they come from the whole group's totals).
    private void BuildResults(IReadOnlyList<ClassicDrawGroup> classicGroups, DrawRerun? rerun = null)
    {
        if (rerun is not null)
            classicGroups = classicGroups
                .Select(g => g.Method == DrawMethod.Pursuit
                    ? g
                    : g with { Group = rerun.Only(g.Group), Start = rerun.FirstFree([g.Group], g.Start, g.Interval) })
                .ToList();
        var separation = SelectedSeparation.Value;
        var assignments = _draw.DrawClassic(classicGroups, separation, considerPreviousDays: ConsiderPreviousDays);

        // Map each assignment back to the participant for display (group name, number, name, sep value).
        var memberByLink = classicGroups
            .SelectMany(g => g.Group.Members.Select(m => (g.Group.Name, Member: m)))
            .ToDictionary(x => x.Member.LinkId);

        ClearResults();
        var rows = new List<DrawResultRowViewModel>(assignments.Count);
        foreach (var a in assignments)
        {
            if (!memberByLink.TryGetValue(a.LinkId, out var info) || rerun?.Missing.Contains(a.LinkId) == false)
                continue;
            rows.Add(new DrawResultRowViewModel(
                a.LinkId,
                info.Name,
                info.Member.Number,
                info.Member.FullName,
                SeparationValueOf(info.Member, separation),
                a.StartTime,
                StartTimeFormat.Format(a.StartTime),
                DrawResultRowViewModel.FormatHistory(info.Member.History),
                _labels.TryGetValue((a.LinkId, 0), out var rating) ? rating : string.Empty,
                _labels.TryGetValue((a.LinkId, 1), out var total) ? total : string.Empty,
                a.HandicapGap));
        }
        foreach (var row in rows.OrderBy(r => r.StartTime).ThenBy(r => r.GroupName))
            Results.Add(row);
        OnPropertyChanged(nameof(HasResults));
    }

    // Display texts of the last run: (link, 0) = rating, (link, 1) = handicap total.
    private readonly Dictionary<(Guid, int), string> _labels = [];

    // The group as the draw takes it: its method with the ratings / totals the earlier days give.
    private ClassicDrawGroup PrepareGroup(
        ClassicDrawGroupRowViewModel row, TimeSpan start, TimeSpan interval, DrawStandings standings, PursuitOptions? pursuit)
    {
        switch (row.Method)
        {
            case DrawMethod.Seeded:
                var ratings = DrawRatings.For(row.Group, standings, Seeding.ToSeedingSettings());
                foreach (var (link, rating) in ratings)
                    _labels[(link, 0)] = rating.Label;
                return new ClassicDrawGroup(row.Group, start, interval, DrawMethod.Seeded,
                    Ratings: ratings.ToDictionary(kv => kv.Key, kv => kv.Value.Rank), SeedCount: Seeding.Count);

            case DrawMethod.Pursuit when pursuit is not null:
                var totals = DrawRatings.Totals(row.Group, standings, Seeding.CheckedDayIds, pursuit.Basis);
                foreach (var (link, total) in totals)
                    _labels[(link, 1)] = total.Time is { } t
                        ? ShownTime.Result(t)
                        : (total.Points ?? 0m).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                return new ClassicDrawGroup(row.Group, start, interval, DrawMethod.Pursuit, Totals: totals, Pursuit: pursuit);

            default:
                return new ClassicDrawGroup(row.Group, start, interval);
        }
    }

    private static string SeparationValueOf(DrawParticipant p, DrawSeparationField separation) => separation switch
    {
        DrawSeparationField.Region => p.RegionName,
        DrawSeparationField.Club => p.ClubName,
        DrawSeparationField.Team => p.Team,
        _ => string.Empty,
    };

    private void ClearGroups()
    {
        foreach (var row in Groups)
        {
            row.FreeMinuteChanged = null;
            row.SettingsChanged = null;
            row.MethodChanged = null;
        }
        Groups.Clear();
    }

    private void ClearResults()
    {
        Results.Clear();
        OnPropertyChanged(nameof(HasResults));
        StatusMessage = string.Empty;
    }
}
