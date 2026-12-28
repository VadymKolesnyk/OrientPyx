using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Operations;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// «Жеребкування»: prepares and runs the start draw for a day. The preparation mirrors the CourseParser
/// draw layout — the day's groups are clustered into start groups (columns), each carrying its first
/// control point and member count, and the user sets a global start, an interval and how many start groups
/// to auto-distribute into. The draw itself (random order inside each group, with same-region/club/team
/// competitors kept off consecutive slots) assigns a concrete start minute to every competitor; the result
/// table is then saved back onto the day's participants (ParticipantDay.StartTime).
///
/// Unlike CourseParser, the data comes from the competition database (the selected day's groups and their
/// real members), and the output is written into the database rather than exported to XML.
/// </summary>
public sealed partial class DrawViewModel : PageViewModelBase
{
    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IStartDrawService _draw;
    private readonly IBusyService _busy;
    private readonly IDialogService _dialogs;
    private readonly IStartOrderFlow _startOrder;

    // Guards SelectedDay sync during LoadAsync so the setter doesn't trigger a reload mid-load.
    private bool _syncingDay;

    // The groups loaded for the selected day (source of truth for what's available to arrange).
    private IReadOnlyList<DrawGroup> _loadedGroups = [];

    // Suppresses the auto-save while the page is being (re)filled from the database — otherwise every
    // property assignment during a load would write the half-restored state straight back.
    private bool _loading;

    // The day the current arrangement/settings belong to; what the auto-save writes to.
    private Guid? _settingsDayId;

    public DrawViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IStartDrawService draw,
        IBusyService busy,
        IDialogService dialogs,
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
        // Default the "keep off consecutive slots" separation to Club — the most common requirement.
        _selectedSeparation = SeparationOptions.First(o => o.Value == DrawSeparationField.Club);
        Seeding = new DrawSeedingViewModel(localization);
        Seeding.Changed += SaveSettings;
        Localization.PropertyChanged += (_, _) => OnPropertyChanged(nameof(PreviousDaysHint));

        // Singleton VM: reload the day list + groups on a competition/day change (marshal to UI).
        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() => LoadAsync().Forget());
        // Live data (another station's writes) — see ReloadAsync.
        ObserveData(bus, session, mode,
            DataArea.Participants, DataArea.ParticipantDays, DataArea.Groups, DataArea.GroupDaySettings, DataArea.Days, DataArea.Settings, DataArea.Relay);
    }

    /// <summary>The «Спосіб» switch shared by the two draw pages.</summary>
    public DrawMethodSwitchViewModel MethodSwitch { get; }

    public override string NavKey => "Nav.Draw";
    public override string TitleKey => "Page.Draw.Title";
    public override string TextKey => "Page.Draw.Text";

    // Lucide "clock".
    public override string IconData =>
        "M12 2a10 10 0 1 0 0 20 10 10 0 0 0 0-20z M12 6v6l4 2";

    // ── Day picker (does NOT touch the session)

    public ObservableCollection<DayOption> DayOptions { get; } = [];

    [ObservableProperty]
    private DayOption? _selectedDay;

    public bool ShowDaySelector => DayOptions.Count > 1;

    // ── Draw controls

    [ObservableProperty]
    private string _globalStart = "11:00:00";

    [ObservableProperty]
    private string _interval = "00:01:00";

    public ObservableCollection<DrawSeparationOption> SeparationOptions { get; }

    [ObservableProperty]
    private DrawSeparationOption _selectedSeparation;

    /// <summary>«Враховувати попередні дні»: steer the order away from the earlier days' start positions
    /// (no repeated first/last starter, no repeated order in a small group). Persisted with the page.</summary>
    [ObservableProperty]
    private bool _considerPreviousDays = true;

    /// <summary>True when at least one member of the loaded day has a start position on an earlier day — the
    /// checkbox is disabled otherwise (nothing to consider on day 1).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PreviousDaysHint))]
    private bool _hasPreviousDays;

    /// <summary>Tooltip of the checkbox: what it does, or why it is disabled.</summary>
    public string PreviousDaysHint
        => Localization.Get(HasPreviousDays ? "Draw.PreviousDays.Hint" : "Draw.PreviousDays.None");

    /// <summary>Page-level seeding («Посів»): the strongest by a rating start last in every individual group.</summary>
    [ObservableProperty]
    private bool _seedingEnabled;

    /// <summary>The «Рейтинг» result column is shown: the last run had «Посів» on.</summary>
    [ObservableProperty]
    private bool _showRatingColumn;

    /// <summary>The seeding fields (only the seeding part is shown on this page).</summary>
    public DrawSeedingViewModel Seeding { get; }

    partial void OnSeedingEnabledChanged(bool value)
    {
        Seeding.ShowSeeding = value;
        SaveSettings();
    }

    [ObservableProperty]
    private int _autoGroupCount = 1;

    /// <summary>
    /// Empty time left after each group before the next group starts on the same lane, entered in the same
    /// hh:mm:ss format as <see cref="Interval"/> ("00:00:00" = groups packed back-to-back). Rounded to a whole
    /// number of interval slots (see <see cref="GapSlots"/>) and applied to the drawn start times, the
    /// per-column time preview / clash detection, and — in proportional mode — as blank vertical space after
    /// each chip so lanes still line up on the timeline.
    /// </summary>
    [ObservableProperty]
    private string _groupGap = "00:00:00";

    /// <summary>
    /// The gap expressed as a whole number of interval slots (empty start minutes), the unit the draw and the
    /// layout work in. The gap duration is divided by the interval and floored; a zero/invalid interval or gap
    /// yields 0. This is what actually spaces the groups apart.
    /// </summary>
    private int GapSlots
    {
        get
        {
            if (!StartTimeFormat.TryParse(GroupGap, out var gapOpt) || gapOpt is not { } gap || gap <= TimeSpan.Zero)
                return 0;
            if (!StartTimeFormat.TryParse(Interval, out var intOpt) || intOpt is not { } interval ||
                interval <= TimeSpan.Zero)
                return 0;
            return (int)(gap.Ticks / interval.Ticks);
        }
    }

    /// <summary>
    /// When on, each group chip's height is made proportional to its member count so a start group reads like
    /// a timeline: groups in different columns that overlap in time line up vertically, making the cross-column
    /// clashes visible by eye. Off = normal content-sized chips.
    /// </summary>
    [ObservableProperty]
    private bool _proportionalHeights;

    // Pixels per competitor when proportional mode is on, plus a floor so a tiny group's chip still fits its text.
    private const double PixelsPerMember = 7.0;
    private const double MinProportionalHeight = 24.0;

    // The fixed gap above every chip (the drop-line holder) is part of each chip's vertical footprint, so it
    // must be subtracted from the proportional height — otherwise columns with more chips drift down by 6px
    // per chip and lanes stop lining up. Keep in sync with the gap Border's Height in DrawView.axaml.
    private const double ChipGap = 6.0;

    // A chip shorter than this can't fit two text rows (name + detail), so its detail moves onto the name line.
    private const double TwoRowMinHeight = 40.0;

    // ── Arrangement + output

    /// <summary>The start groups (columns), each an ordered set of groups.</summary>
    public ObservableCollection<DrawStartGroupViewModel> StartGroups { get; } = [];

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

    // Loads the selected day's groups + members and seeds the initial start groups. When the day has saved
    // settings (the values last entered here) they are restored — start/interval/gap, separation and the lane
    // arrangement; otherwise the day opens distributed into 5 balanced start groups (the same split the «Авто»
    // button applies), clamped down when the day has fewer groups. Clears any prior draw.
    private async Task ReloadGroupsAsync()
    {
        if (SelectedDay?.Day is not { } day)
        {
            _settingsDayId = null;
            _loadedGroups = [];
            StartGroups.Clear();
            ClearResults();
            return;
        }

        var data = await _busy.RunAsync(() => _editor.GetDrawPrepDataAsync(day.Id));
        var saved = await _busy.RunAsync(() => _editor.GetDrawSettingsAsync(day.Id, DrawSettingsKind.Lanes));
        var numberFields = (await _busy.RunAsync(() => _editor.GetCustomFieldsAsync()))
            .Where(f => f.Kind == CustomFieldKind.Number).ToList();

        _loading = true;
        try
        {
            _settingsDayId = day.Id;
            _loadedGroups = data.Groups;
            HasPreviousDays = _loadedGroups.Any(g => g.Members.Any(m => m.History.Count > 0));
            Seeding.Load(saved?.Seeding ?? new SeedingSettings(), saved?.Pursuit ?? new PursuitSettings(),
                DayOptions.Where(o => o.Day is not null && o.Day.Number < day.Number).Select(o => o.Day!),
                numberFields);

            if (saved is not null)
            {
                GlobalStart = saved.GlobalStart;
                Interval = saved.Interval;
                GroupGap = saved.GroupGap;
                ProportionalHeights = saved.ProportionalHeights;
                SelectedSeparation = SeparationOptions.FirstOrDefault(o => o.Value == saved.Separation)
                                     ?? SelectedSeparation;
                ConsiderPreviousDays = saved.ConsiderPreviousDays;
                SeedingEnabled = saved.SeedingEnabled;
                AutoGroupCount = Math.Clamp(saved.AutoGroupCount, 1, 50);
                RestoreStartGroups(saved.Lanes);
            }
            else
            {
                // Default the auto-distribute count to 5 start groups (clamped down if the day has fewer
                // groups), then build that many balanced lanes.
                AutoGroupCount = Math.Clamp(5, 1, Math.Max(1, _loadedGroups.Count));
                DistributeIntoStartGroups(AutoGroupCount);
            }
        }
        finally
        {
            _loading = false;
        }

        ClearResults();
        RecomputeColumnTimes();
    }

    // Rebuilds the lanes from a saved arrangement. Group ids that no longer run on the day are skipped, and
    // any group the saved state doesn't mention (added since) lands in the first lane so nothing is lost.
    // Groups with no members are left out entirely, exactly as the auto-distribution does.
    private void RestoreStartGroups(IReadOnlyList<DrawLaneSettings> lanes) =>
        ShowLanes(DrawLanes.Restore(_loadedGroups, lanes));

    // Writes the current page state onto the day so reopening the page restores it. Skipped while a load is
    // in progress (a load assigns the very properties that trigger this) and when no day is selected.
    private void SaveSettings()
    {
        if (_loading || _settingsDayId is not { } dayId)
            return;

        var settings = new DrawSettings
        {
            Separation = SelectedSeparation.Value,
            ConsiderPreviousDays = ConsiderPreviousDays,
            SeedingEnabled = SeedingEnabled,
            Seeding = Seeding.ToSeedingSettings(),
            GlobalStart = GlobalStart,
            Interval = Interval,
            GroupGap = GroupGap,
            AutoGroupCount = AutoGroupCount,
            ProportionalHeights = ProportionalHeights,
            Lanes = StartGroups
                .Select(c => new DrawLaneSettings { GroupIds = c.Groups.Select(g => g.GroupId).ToList() })
                .ToList(),
        };

        // Fire-and-forget: the settings are a convenience, a failed write must not block the page.
        _ = _editor.SaveDrawSettingsAsync(dayId, DrawSettingsKind.Lanes, settings);
    }

    partial void OnGlobalStartChanged(string value)
    {
        RecomputeColumnTimes();
        SaveSettings();
    }

    partial void OnIntervalChanged(string value)
    {
        RecomputeColumnTimes();
        SaveSettings();
    }

    partial void OnGroupGapChanged(string value)
    {
        RecomputeColumnTimes();
        SaveSettings();
    }

    partial void OnProportionalHeightsChanged(bool value)
    {
        ApplyChipHeights();
        SaveSettings();
    }

    partial void OnSelectedSeparationChanged(DrawSeparationOption value) => SaveSettings();

    partial void OnConsiderPreviousDaysChanged(bool value) => SaveSettings();

    partial void OnAutoGroupCountChanged(int value) => SaveSettings();

    // Sizes every chip according to the current mode: proportional to the member count (timeline view) or
    // content-sized (NaN) in normal mode. Called whenever the mode toggles or the arrangement changes.
    //
    // The chip's footprint is (chip height + the 6px gap above it); we want that footprint proportional to the
    // member count so lanes line up. So the chip itself gets (members × px − gap), floored at a minimum, and
    // when that floor kicks in for a short group the detail row is folded onto the name line (Compact).
    private void ApplyChipHeights()
    {
        var gap = GapSlots;
        foreach (var column in StartGroups)
        {
            // The trailing gap after the last non-empty group in a lane is not laid out (mirrors the draw), so
            // find that group and skip adding its gap space.
            var lastWithMembers = -1;
            for (var i = 0; i < column.Groups.Count; i++)
                if (column.Groups[i].MemberCount > 0)
                    lastWithMembers = i;

            for (var i = 0; i < column.Groups.Count; i++)
            {
                var item = column.Groups[i];
                if (!ProportionalHeights)
                {
                    item.ProportionalHeight = double.NaN;
                    item.Compact = false;
                    item.ShowTooltip = false;
                    continue;
                }

                var footprint = Math.Max(MinProportionalHeight, item.MemberCount * PixelsPerMember);
                // Add the empty-minute gap as blank space at the bottom of the chip so the next group on this
                // lane sits lower and lanes still line up on the timeline. No gap after the last real group.
                if (item.MemberCount > 0 && i != lastWithMembers)
                    footprint += gap * PixelsPerMember;
                item.ProportionalHeight = footprint - ChipGap;
                item.Compact = footprint < TwoRowMinHeight;
                // Small groups clip in proportional mode — give them a hover tooltip with the full info.
                item.ShowTooltip = item.MemberCount < 4;
            }
        }
    }

    // Recomputes the per-group start time shown in each column, using the same sequential layout the draw
    // applies (each group starts after the previous group's members in its column).
    private void RecomputeColumnTimes()
    {
        if (!StartTimeFormat.TryParse(GlobalStart, out var startOpt) || startOpt is not { } start ||
            !StartTimeFormat.TryParse(Interval, out var intervalOpt) || intervalOpt is not { } interval)
        {
            foreach (var column in StartGroups)
            {
                foreach (var item in column.Groups)
                {
                    item.StartLabel = string.Empty;
                    item.FirstControlClash = false;
                    item.CourseClash = false;
                    item.ClashPeers = [];
                }
                column.FooterText = string.Empty;
            }
            ApplyChipHeights();
            return;
        }

        // Slot-based layout: each group's members occupy a half-open run of integer start slots [start, end)
        // within its column, the next group following on. Tracking slots (not formatted times) lets us detect
        // collisions across columns regardless of the interval.
        var gap = GapSlots;
        foreach (var column in StartGroups)
        {
            var offset = 0;
            // Track the last slot actually occupied by a competitor so a trailing gap doesn't inflate the
            // footer's "last start" time.
            var lastOccupied = -1;
            foreach (var item in column.Groups)
            {
                var time = start + TimeSpan.FromTicks(interval.Ticks * offset);
                item.StartLabel = StartTimeFormat.Format(time);
                item.FirstSlot = offset;
                if (item.MemberCount > 0)
                {
                    offset += item.MemberCount;
                    lastOccupied = offset - 1;
                    offset += gap; // empty minutes before the next group on this lane
                }
            }
            column.FooterText = lastOccupied >= 0
                ? StartTimeFormat.Format(start + TimeSpan.FromTicks(interval.Ticks * lastOccupied))
                : string.Empty;
            column.RaiseTotalsChanged();
        }

        RecomputeClashes(start, interval);
        ApplyChipHeights();
    }

    // Flags groups whose start-slot run overlaps a group in a DIFFERENT column. A shared first control on an
    // overlapping minute means two runners would punch the same opening control at once (FirstControlClash →
    // КП N shown red); identical full courses is the stronger case (CourseClash → whole chip red). A group
    // with no members occupies no slots and never clashes.
    private void RecomputeClashes(TimeSpan start, TimeSpan interval)
    {
        var all = StartGroups
            .SelectMany((column, ci) => column.Groups.Select(g => (Column: ci, Item: g)))
            .ToList();

        // Collect the clashing peers per item so the on-chip «?» dialog can explain the why. Keyed by item;
        // the recorded lane is 1-based and the overlap window is formatted from the shared start slots.
        var peers = all.ToDictionary(x => x.Item, _ => new List<DrawClashPeer>());

        foreach (var (_, item) in all)
        {
            item.FirstControlClash = false;
            item.CourseClash = false;
        }

        for (var a = 0; a < all.Count; a++)
        {
            var (ca, ia) = all[a];
            // A group with no members occupies no slots; a free-order format (за вибором / рогейн /
            // score-by-time) has no meaningful opening control — neither takes part in clash checks.
            if (ia.MemberCount == 0 || !ia.ChecksClash)
                continue;
            for (var b = a + 1; b < all.Count; b++)
            {
                var (cb, ib) = all[b];
                if (cb == ca || ib.MemberCount == 0 || !ib.ChecksClash)
                    continue; // same column never collides — its groups are sequential
                if (!SlotsOverlap(ia, ib))
                    continue;

                var sameCourse = SameCourse(ia, ib);
                // The opening controls the two groups share: one code for a fixed course, possibly several
                // across scatter variants. What lights the «КП N» warning red (and is named in the dialog).
                var sharedFirst = SharedFirstControls(ia, ib);
                if (sameCourse)
                {
                    ia.CourseClash = true;
                    ib.CourseClash = true;
                }
                else if (sharedFirst.Count > 0)
                {
                    ia.FirstControlClash = true;
                    ib.FirstControlClash = true;
                }
                else
                {
                    continue; // overlapping in time but nothing shared — not a clash
                }

                var sharedLabel = string.Join(", ", sharedFirst);
                var (from, to) = OverlapWindow(ia, ib, start, interval);
                // Each is the other's peer, recorded in the other's lane.
                peers[ia].Add(new DrawClashPeer(ib, cb + 1, sameCourse, sharedLabel, from, to));
                peers[ib].Add(new DrawClashPeer(ia, ca + 1, sameCourse, sharedLabel, from, to));
            }
        }

        foreach (var (_, item) in all)
            item.ClashPeers = peers[item];
    }

    // The opening controls two groups share, case-insensitive and deduplicated in the first group's order. For
    // a fixed course this is at most one code; for scatter it is every first-of-variant control they have in
    // common (option "спільне будь-яке перше КП варіантів"). Empty when they open on entirely different controls.
    private static IReadOnlyList<string> SharedFirstControls(DrawGroupItemViewModel a, DrawGroupItemViewModel b)
    {
        if (a.FirstControls.Count == 0 || b.FirstControls.Count == 0)
            return [];
        var bSet = new HashSet<string>(b.FirstControls, StringComparer.OrdinalIgnoreCase);
        return a.FirstControls
            .Where(bSet.Contains)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // Formats the inclusive window of start times two overlapping groups share, from their overlapping slot
    // range. Both groups start at the global start; slot N maps to (start + N × interval).
    private static (string From, string To) OverlapWindow(
        DrawGroupItemViewModel a, DrawGroupItemViewModel b, TimeSpan start, TimeSpan interval)
    {
        var from = Math.Max(a.FirstSlot, b.FirstSlot);
        var to = Math.Min(a.FirstSlot + a.MemberCount, b.FirstSlot + b.MemberCount) - 1;
        if (to < from)
            return (string.Empty, string.Empty);
        return (
            StartTimeFormat.Format(start + TimeSpan.FromTicks(interval.Ticks * from)),
            StartTimeFormat.Format(start + TimeSpan.FromTicks(interval.Ticks * to)));
    }

    private static bool SlotsOverlap(DrawGroupItemViewModel a, DrawGroupItemViewModel b)
    {
        var aEnd = a.FirstSlot + a.MemberCount;
        var bEnd = b.FirstSlot + b.MemberCount;
        return a.FirstSlot < bEnd && b.FirstSlot < aEnd;
    }

    // True when the two groups run the identical distance — the strong clash (whole chip red). For scatter that
    // means the identical SET of variant orders (a runner on either could be sent down the same order); for a
    // fixed course it means the identical control sequence.
    private static bool SameCourse(DrawGroupItemViewModel a, DrawGroupItemViewModel b)
    {
        if (a.Variants.Count > 0 || b.Variants.Count > 0)
            return SameVariantSet(a.Variants, b.Variants);

        var ca = a.CourseControls;
        var cb = b.CourseControls;
        if (ca.Count == 0 || ca.Count != cb.Count)
            return false;
        for (var i = 0; i < ca.Count; i++)
            if (!string.Equals(ca[i], cb[i], StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }

    // True when two scatter groups have the identical set of variant orders (order of the variants in the list
    // ignored; each variant compared as an ordered control sequence). False if either side has no variants.
    private static bool SameVariantSet(
        IReadOnlyList<IReadOnlyList<string>> a, IReadOnlyList<IReadOnlyList<string>> b)
    {
        if (a.Count == 0 || a.Count != b.Count)
            return false;
        var keys = a.Select(VariantKey).ToList();
        var otherKeys = b.Select(VariantKey).ToList();
        keys.Sort(StringComparer.OrdinalIgnoreCase);
        otherKeys.Sort(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < keys.Count; i++)
            if (!string.Equals(keys[i], otherKeys[i], StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }

    private static string VariantKey(IReadOnlyList<string> controls) =>
        string.Join("→", controls.Select(c => c.Trim()));

    // ── Commands

    [RelayCommand]
    private void IncrementAutoGroupCount() => AutoGroupCount = Math.Min(50, AutoGroupCount + 1);

    [RelayCommand]
    private void DecrementAutoGroupCount() => AutoGroupCount = Math.Max(1, AutoGroupCount - 1);

    /// <summary>Adds an empty start group (column) the user can move groups into.</summary>
    [RelayCommand]
    private void AddStartGroup()
    {
        StartGroups.Add(new DrawStartGroupViewModel(StartGroups.Count, Localization));
        SaveSettings();
    }

    /// <summary>Removes a start group; its groups fall back into the first column so none are lost.</summary>
    [RelayCommand]
    private void RemoveStartGroup(DrawStartGroupViewModel? column)
    {
        if (column is null || !StartGroups.Contains(column))
            return;
        if (StartGroups.Count == 1)
        {
            column.Groups.Clear();
        }
        else
        {
            StartGroups.Remove(column);
            if (column.Groups.Count > 0)
            {
                var target = StartGroups[0];
                foreach (var g in column.Groups)
                    target.Groups.Add(g);
            }
        }
        Reindex();
        RecomputeColumnTimes();
        SaveSettings();
    }

    /// <summary>
    /// Opens the «?» explanation for a highlighted (red) group chip: names every group it overlaps with,
    /// which lane they sit in, whether they share only the opening control or the whole course, and the exact
    /// window of start times the two share. A no-op for a chip with no clash.
    /// </summary>
    [RelayCommand]
    private async Task ShowClashHelp(DrawGroupItemViewModel? item)
    {
        if (item is null || item.ClashPeers.Count == 0)
            return;

        string L(string key) => Localization.Get(key);

        // Title + intro: strongest clash type wins (identical course is stronger than a shared first control).
        // The shared opening controls named in the intro are the union of what every first-control peer shares.
        var anySameCourse = item.CourseClash;
        var sharedFirst = string.Join(", ", item.ClashPeers
            .Where(p => !p.SameCourse && p.SharedControls.Length > 0)
            .SelectMany(p => p.SharedControls.Split(", ", StringSplitOptions.RemoveEmptyEntries))
            .Distinct(StringComparer.OrdinalIgnoreCase));
        var title = string.Format(L("Draw.Clash.Title"), item.Name);
        var intro = anySameCourse
            ? string.Format(L("Draw.Clash.Intro.Course"), item.Name)
            : string.Format(L("Draw.Clash.Intro.FirstControl"), item.Name, sharedFirst);

        var courseLabel = CourseLabel(item, L);

        var entries = new List<DrawClashEntry>();
        foreach (var peer in item.ClashPeers)
        {
            var heading = string.Format(L("Draw.Clash.Peer.Heading"), peer.Group.Name, peer.LaneNumber);

            var details = new List<string>
            {
                peer.SameCourse
                    ? L("Draw.Clash.Peer.SameCourse")
                    : string.Format(L("Draw.Clash.Peer.SameFirst"), peer.SharedControls),
            };
            if (!string.IsNullOrEmpty(peer.OverlapFrom))
                details.Add(string.Format(L("Draw.Clash.Peer.Window"), peer.OverlapFrom, peer.OverlapTo));
            var peerCourse = CourseLabel(peer.Group, L);
            if (peerCourse.Length > 0)
                details.Add(peerCourse);

            entries.Add(new DrawClashEntry(heading, details));
        }

        await _dialogs.ShowDrawClashHelpAsync(
            new DrawClashHelpViewModel(Localization, title, intro, courseLabel, entries));
    }

    // The "Дистанція: …" line for a group in the clash dialog. A fixed course lists its control sequence; a
    // scatter group lists each variant order on its own line (so the several valid orders are all visible).
    private static string CourseLabel(DrawGroupItemViewModel item, Func<string, string> L)
    {
        if (item.Variants.Count > 0)
        {
            var orders = item.Variants
                .Where(v => v.Count > 0)
                .Select(v => string.Join(" → ", v));
            return $"{L("Draw.Clash.CoursePrefix")} {string.Join(" | ", orders)}";
        }

        return item.CourseControls.Count > 0
            ? $"{L("Draw.Clash.CoursePrefix")} {string.Join(" → ", item.CourseControls)}"
            : string.Empty;
    }

    /// <summary>
    /// Drag-and-drop move: relocates <paramref name="item"/> into <paramref name="targetColumn"/> at
    /// <paramref name="targetIndex"/> (clamped). Mirrors the reference draw modal's moveLabelTo — when the
    /// drop stays in the same column and the item was before the target, the index is shifted back by one so
    /// the visual drop position is honoured. A no-op when the item isn't found or nothing actually changes.
    /// Called from the View's drop handler; the arrow buttons remain as a keyboard/click fallback.
    /// </summary>
    public void MoveGroupTo(DrawGroupItemViewModel? item, DrawStartGroupViewModel? targetColumn, int targetIndex)
    {
        if (item is null || targetColumn is null || !StartGroups.Contains(targetColumn))
            return;

        var fromIdx = IndexOfColumnContaining(item);
        if (fromIdx < 0)
            return;
        var sourceColumn = StartGroups[fromIdx];
        var sourceIndex = sourceColumn.Groups.IndexOf(item);

        var to = targetIndex;
        if (ReferenceEquals(sourceColumn, targetColumn) && sourceIndex < to)
            to--;
        to = Math.Clamp(to, 0, ReferenceEquals(sourceColumn, targetColumn)
            ? sourceColumn.Groups.Count - 1
            : targetColumn.Groups.Count);

        if (ReferenceEquals(sourceColumn, targetColumn) && sourceIndex == to)
            return; // dropped onto itself — nothing to do

        sourceColumn.Groups.Remove(item);
        targetColumn.Groups.Insert(to, item);
        RecomputeColumnTimes();
        SaveSettings();
    }

    // ── Drag visuals
    // Driven by the View's drag handlers; pure presentation state (transparency of the dragged chip, the
    // hovered-column highlight, and the single insertion line between chips).

    /// <summary>Marks the chip being dragged so the View renders it semi-transparent.</summary>
    public void BeginDrag(DrawGroupItemViewModel? item)
    {
        if (item is not null)
            item.IsDragging = true;
    }

    /// <summary>Clears the dragged-chip transparency and any drop indicators (drag finished/cancelled).</summary>
    public void EndDrag()
    {
        foreach (var column in StartGroups)
        {
            column.IsDropTarget = false;
            column.ShowDropLineAtEnd = false;
            foreach (var item in column.Groups)
            {
                item.IsDragging = false;
                item.ShowDropLineBefore = false;
            }
        }
    }

    /// <summary>
    /// Shows the drop indicator for a hover over <paramref name="column"/> at <paramref name="index"/>: the
    /// column is highlighted and a single insertion line is drawn before the chip at that index (or below the
    /// last chip when the index is at the end). Clears every other column's indicators first so only one is
    /// ever shown.
    /// </summary>
    public void SetDropIndicator(DrawStartGroupViewModel? column, int index)
    {
        foreach (var c in StartGroups)
        {
            var isTarget = ReferenceEquals(c, column);
            c.IsDropTarget = isTarget;
            c.ShowDropLineAtEnd = isTarget && index >= c.Groups.Count;
            for (var i = 0; i < c.Groups.Count; i++)
                c.Groups[i].ShowDropLineBefore = isTarget && i == index;
        }
    }

    /// <summary>Redistributes the day's groups into <see cref="AutoGroupCount"/> balanced start groups.</summary>
    [RelayCommand]
    private void AutoGroup()
    {
        DistributeIntoStartGroups(Math.Max(1, AutoGroupCount));
        ClearResults();
        RecomputeColumnTimes();
        SaveSettings();
    }

    /// <summary>
    /// Rebuilds <see cref="StartGroups"/> by clustering the loaded groups into <paramref name="target"/>
    /// balanced start groups (lanes), each with roughly the same number of competitors. Groups that share a
    /// first control point stay together (they can't start on different lanes at the same minute), packed
    /// greedily (largest first) into the lightest lane — the standard balanced split the CourseParser modal
    /// does. Used both by the «Авто» button and on day load.
    /// </summary>
    private void DistributeIntoStartGroups(int target) =>
        ShowLanes(DrawLanes.Distribute(_loadedGroups, target)); // first-control clusters, LPT-balanced (shared with MCP)

    private void ShowLanes(IEnumerable<IReadOnlyList<DrawGroup>> lanes)
    {
        StartGroups.Clear();
        foreach (var lane in lanes)
        {
            var column = new DrawStartGroupViewModel(StartGroups.Count, Localization);
            foreach (var group in lane)
                column.Groups.Add(new DrawGroupItemViewModel(group));
            StartGroups.Add(column);
        }
    }

    /// <summary>
    /// Re-sorts one start group into the conventional lane order (<see cref="StartGroupOrder"/>): Ч21Е/Ж21Е,
    /// then 75/65/55, then 12/14/16, the rest in their current order. The «Авто» split applies the same order.
    /// </summary>
    [RelayCommand]
    private void SortStartGroup(DrawStartGroupViewModel? column)
    {
        if (column is null || column.Groups.Count < 2)
            return;
        var sorted = StartGroupOrder.Sort(column.Groups, g => g.Name);
        if (sorted.SequenceEqual(column.Groups))
            return;
        column.Groups.Clear();
        foreach (var item in sorted)
            column.Groups.Add(item);
        ClearResults();
        RecomputeColumnTimes();
        SaveSettings();
    }

    /// <summary>
    /// Runs the draw and writes the resulting start times straight onto the day's participants
    /// (ParticipantDay.StartTime) — there is no separate "save" step. Asks for confirmation first, since this
    /// overwrites every participant's start time on the day.
    /// </summary>
    [RelayCommand]
    private async Task RunDrawAsync()
    {
        StatusMessage = string.Empty;

        if (!await EnsureDayEditableAsync())
            return;

        if (!StartTimeFormat.TryParse(GlobalStart, out var startOpt) || startOpt is not { } start)
        {
            StatusMessage = Localization.Get("Draw.Error.Start");
            return;
        }
        if (!StartTimeFormat.TryParse(Interval, out var intervalOpt) || intervalOpt is not { } interval)
        {
            StatusMessage = Localization.Get("Draw.Error.Interval");
            return;
        }

        if (_settingsDayId is not { } drawDay
            || await DrawRunQuestion.AskAsync(_dialogs, Localization, _editor, _busy, drawDay, "Draw.Run.ConfirmMessage") is not { } answer)
            return;

        IReadOnlyDictionary<Guid, DrawRating>? ratings = null;
        if (SeedingEnabled && _settingsDayId is { } standingsDay)
        {
            var standings = await _busy.RunAsync(() =>
                _editor.GetDrawStandingsAsync(standingsDay, Seeding.CheckedDayIds, Seeding.FieldKey));
            var seeding = Seeding.ToSeedingSettings();
            var all = new Dictionary<Guid, DrawRating>();
            foreach (var g in _loadedGroups.Where(g => g.IsIndividual))
                foreach (var (link, rating) in BusinessLogic.Services.DrawRatings.For(g, standings, seeding))
                    all[link] = rating;
            ratings = all;
        }

        BuildResults(start, interval, ratings, answer.Missing);

        if (Results.Count == 0)
        {
            StatusMessage = Localization.Get("Draw.Error.NoDraw");
            return;
        }

        var assignments = Results
            .Select(r => new DrawStartAssignment(r.LinkId, r.StartTime))
            .ToList();

        var saved = await _busy.RunAsync(() => _editor.SaveDrawStartTimesAsync(assignments));
        StatusMessage = string.Format(Localization.Get("Draw.Saved"), saved);
    }

    // Runs the draw for the current arrangement and fills the result table (ordered by start time). Pure
    // computation — does not persist anything. rerun = only the runners without a start time, each lane going on after
    // its last start.
    private void BuildResults(TimeSpan start, TimeSpan interval, IReadOnlyDictionary<Guid, DrawRating>? ratings = null,
        BusinessLogic.Services.DrawRerun? rerun = null)
    {
        var separation = SelectedSeparation.Value;
        var startGroups = StartGroups
            .Select(c => (IReadOnlyList<DrawGroup>)c.Groups.Select(g => g.Group).ToList())
            .ToList();

        IReadOnlyList<DrawStartAssignment> Draw(IReadOnlyList<IReadOnlyList<DrawGroup>> lanes, TimeSpan from) => _draw.Draw(
            lanes, from, interval, separation, GapSlots, considerPreviousDays: ConsiderPreviousDays,
            ratings: ratings?.ToDictionary(kv => kv.Key, kv => kv.Value.Rank), seedCount: ratings is null ? null : Seeding.Count);
        var assignments = rerun is null
            ? Draw(startGroups, start)
            : startGroups
                .SelectMany(lane => Draw([lane.Select(rerun.Only).ToList()], rerun.FirstFree(lane, start, interval)))
                .ToList();

        // Map each assignment back to the participant for display (group name, number, name, sep value).
        var memberByLink = _loadedGroups
            .SelectMany(g => g.Members.Select(m => (g.Name, Member: m)))
            .ToDictionary(x => x.Member.LinkId);

        ClearResults();
        var rows = new List<DrawResultRowViewModel>(assignments.Count);
        foreach (var a in assignments)
        {
            if (!memberByLink.TryGetValue(a.LinkId, out var info))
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
                ratings is not null && ratings.TryGetValue(a.LinkId, out var rating) ? rating.Label : string.Empty)
            {
                ShowRating = ratings is not null
            });
        }
        foreach (var row in rows.OrderBy(r => r.StartTime).ThenBy(r => r.GroupName))
            Results.Add(row);
        ShowRatingColumn = ratings is not null;
        OnPropertyChanged(nameof(HasResults));
    }

    private static string SeparationValueOf(DrawParticipant p, DrawSeparationField separation) => separation switch
    {
        DrawSeparationField.Region => p.RegionName,
        DrawSeparationField.Club => p.ClubName,
        DrawSeparationField.Team => p.Team,
        _ => string.Empty,
    };

    private int IndexOfColumnContaining(DrawGroupItemViewModel item)
    {
        for (var i = 0; i < StartGroups.Count; i++)
            if (StartGroups[i].Groups.Contains(item))
                return i;
        return -1;
    }

    private void Reindex()
    {
        for (var i = 0; i < StartGroups.Count; i++)
            StartGroups[i].Index = i;
    }

    private void ClearResults()
    {
        Results.Clear();
        ShowRatingColumn = false;
        OnPropertyChanged(nameof(HasResults));
        StatusMessage = string.Empty;
    }
}
