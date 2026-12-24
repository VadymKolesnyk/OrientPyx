using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// One editable row in the groups grid. Wraps a single <see cref="GroupDayRow"/> (a group joined
/// with its settings on the current day). Edits do not save directly — each change invokes the
/// page-supplied <c>requestSave</c> callback, which debounces and persists in the background.
///
/// Which type-specific cells are relevant (course order, control count, required count, penalty,
/// time limit) is decided by the row's effective discipline via <see cref="IDisciplineStrategy"/> —
/// no competition rules live here.
/// </summary>
public sealed partial class GroupDayRowViewModel : ObservableObject
{
    private readonly Guid _settingsId;
    private readonly Guid _groupId;
    private int _order;
    private DisciplineId _dayDefaultDiscipline;
    private int _participantCount;
    private readonly IDisciplineStrategyProvider _strategies;
    // The page's save callback, told which column changed (its header key) for the undo step's label.
    private readonly Action<GroupDayRowViewModel, string> _requestSave;
    private readonly Action<GroupDayRowViewModel>? _requestLegCountSave;

    // The year a group's age window is read in for the «Рівень розрядів» hint (the day's year).
    private readonly int _rankYear;

    private bool _initialized;
    private bool _showingLegCount;

    [ObservableProperty]
    private string _name;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CourseOrderDisplay))]
    private string _courseOrder;

    // How many named courses (scatter variants / relay leg courses) this group has on the day. Kept live by the
    // page's bottom variants editor; the page's variants header shows it.
    [ObservableProperty]
    private int _scatterVariantCount;

    // Control-point count of the LONGEST named course. A group with several courses (see HasSeveralCourses) reports
    // this in the control-count cell (its single-order field is unused), so the variants editor keeps it live too.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ControlCountText))]
    private int _scatterMaxControlCount;

    // Relay: how the legs get their courses — anything but «одна дистанція групи» leaves the group's order unused.
    private RelayCourseMode _relayCourseMode;

    [ObservableProperty]
    private string _distanceText;

    /// <summary>«Набір, м» — the course's climb; blank = unknown.</summary>
    [ObservableProperty]
    private string _climbText;

    [ObservableProperty]
    private string _requiredCountText;

    [ObservableProperty]
    private string _penaltyText;

    [ObservableProperty]
    private string _timeLimitText;

    /// <summary>«Макс. запізнення» (rogaine, score-by-time) as hh:mm:ss; an unset value shows the discipline's
    /// default (30 min), like the penalty rate.</summary>
    [ObservableProperty]
    private string _maxLateText;
    [ObservableProperty]
    private string _punchIntervalText;

    /// <summary>«Етапів»: the relay group's leg count as typed in the grid. It is saved with the relay settings (not
    /// with the row), so a change goes to the page's own callback.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(LegCountDisplay))]
    [NotifyPropertyChangedFor(nameof(LegCountInvalid))]
    private string _legCountText;

    [ObservableProperty]
    private DisciplineOverrideOption _selectedDiscipline;

    [ObservableProperty]
    private string _courseSetter;

    [ObservableProperty]
    private string _courseSetterCategory;

    [ObservableProperty]
    private PointsRuleOption _selectedPointsRule;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RankLevelTooYoung))]
    [NotifyPropertyChangedFor(nameof(RankLevelTooYoungTooltip))]
    private RankLevelOption _selectedRankLevel;

    [ObservableProperty]
    private string _masterCountText;

    /// <summary>Earliest allowed birth year, inclusive ("не старше"); blank = no lower bound. Group-level.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(RankLevelTooYoung))]
    [NotifyPropertyChangedFor(nameof(RankLevelTooYoungTooltip))]
    private string _minBirthYearText;

    /// <summary>Latest allowed birth year, inclusive ("не молодше"); blank = no upper bound. Group-level.</summary>
    [ObservableProperty]
    private string _maxBirthYearText;

    /// <summary>«Мін. сума віку» of a veterans' relay («Ж135»); blank = none. Group-level, like the age window.</summary>
    [ObservableProperty]
    private string _minAgeSumText;

    /// <summary>
    /// The competition-wide course-setter, shown as the cell placeholder when this group's own override
    /// is blank (so an empty cell reads the inherited global value, greyed). Kept live by the page when
    /// the global value changes above the table.
    /// </summary>
    [ObservableProperty]
    private string _courseSetterPlaceholder = string.Empty;

    /// <summary>
    /// The competition-wide course-setter judge category (the raw global value). The cell binds to
    /// <see cref="EffectiveCourseSetterCategoryPlaceholder"/>, not this, so the global category is only
    /// suggested when the group hasn't overridden the course-setter name.
    /// </summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(EffectiveCourseSetterCategoryPlaceholder))]
    private string _courseSetterCategoryPlaceholder = string.Empty;

    /// <summary>
    /// The category placeholder actually shown in the cell: the global category, but only while this
    /// group inherits the course-setter name (its own <see cref="CourseSetter"/> is blank). Once the
    /// group sets its own course-setter, it no longer inherits the global category as a hint.
    /// </summary>
    public string EffectiveCourseSetterCategoryPlaceholder =>
        string.IsNullOrWhiteSpace(CourseSetter) ? CourseSetterCategoryPlaceholder : string.Empty;

    public GroupDayRowViewModel(
        GroupDayRow row,
        ILocalizationService localization,
        IDisciplineStrategyProvider strategies,
        IReadOnlyList<PointsRuleOption> pointsRuleOptions,
        string courseSetterPlaceholder,
        string courseSetterCategoryPlaceholder,
        Action<GroupDayRowViewModel, string> requestSave,
        Action<GroupDayRowViewModel>? requestLegCountSave = null,
        int? rankYear = null)
    {
        _rankYear = rankYear ?? DateTime.Today.Year;
        _settingsId = row.SettingsId;
        _groupId = row.GroupId;
        _order = row.Order;
        _dayDefaultDiscipline = row.DayDefaultDiscipline;
        _participantCount = row.ParticipantCount;
        _strategies = strategies;
        _requestSave = requestSave;
        _requestLegCountSave = requestLegCountSave;
        Localization = localization;

        _disciplineOptions = BuildDisciplineOptions(row);

        _name = row.Name;
        _courseOrder = row.CourseOrder;
        _scatterVariantCount = row.ScatterVariantCount;
        _scatterMaxControlCount = row.ScatterMaxControlCount;
        _relayCourseMode = row.CourseMode;
        _distanceText = FormatDecimal(row.DistanceKm);
        _climbText = FormatInt(row.ClimbMeters);
        _requiredCountText = FormatInt(row.RequiredControlCount);
        _penaltyText = FormatDecimal(row.PenaltyPerMinute);
        _timeLimitText = FormatTime(row.TimeLimitSeconds);
        _maxLateText = FormatTime(row.MaxLateSeconds);
        _punchIntervalText = FormatTime(row.PunchIntervalSeconds);
        _neutralLegs = row.NeutralLegs ?? string.Empty;
        _legCountText = FormatInt(row.LegCount);
        _courseSetter = row.CourseSetter;
        _courseSetterCategory = row.CourseSetterCategory;
        _courseSetterPlaceholder = courseSetterPlaceholder ?? string.Empty;
        _courseSetterCategoryPlaceholder = courseSetterCategoryPlaceholder ?? string.Empty;
        _selectedDiscipline = DisciplineOptions.First(o => o.Value == row.DisciplineOverride);

        _sharedPointsRuleOptions = pointsRuleOptions;
        (_pointsRuleOptions, _selectedPointsRule) = ResolvePointsRule(pointsRuleOptions, row.PointsRuleId);

        // Rank-level options: one per GroupRankLevel value (None / Adult / Junior).
        RankLevelOptions =
        [
            new RankLevelOption(GroupRankLevel.None, localization),
            new RankLevelOption(GroupRankLevel.Adult, localization),
            new RankLevelOption(GroupRankLevel.Junior, localization),
        ];
        _selectedRankLevel = RankLevelOptions.First(o => o.Value == row.RankLevel);
        _masterCountText = FormatInt(row.MasterCount);
        _minBirthYearText = FormatInt(row.MinBirthYear);
        _maxBirthYearText = FormatInt(row.MaxBirthYear);
        _minAgeSumText = FormatInt(row.MinAgeSum);

        // Rogaine penalises over-time by a default rate (1 бал/min), so show that default in the cell when the
        // group set none — the user can still change or clear it (clearing falls back to the same default).
        if (_penaltyText.Length == 0 && Strategy.DefaultPenaltyPerMinute is { } rate)
            _penaltyText = FormatDecimal(rate);
        // Likewise the late-finish window: a blank one shows the default (30 min) it falls back to.
        if (_maxLateText.Length == 0 && Strategy.DefaultMaxLate is { } window)
            _maxLateText = FormatTime((int)window.TotalSeconds);
        // And the team's punch interval (1 min); 0 stays 0 — not checked.
        if (_punchIntervalText.Length == 0 && Strategy.DefaultPunchInterval is { } interval)
            _punchIntervalText = FormatTime((int)interval.TotalSeconds);

        _initialized = true;
    }

    public ILocalizationService Localization { get; }

    /// <summary>Key used by the page for debounce timers, delete and as the row identity.</summary>
    public Guid Id => _settingsId;

    /// <summary>Parent group id; needed for the cascade-delete check on removal.</summary>
    public Guid GroupId => _groupId;

    /// <summary>Discipline options (value + localized label) shown in the Discipline ComboBox.</summary>
    [ObservableProperty]
    private IReadOnlyList<DisciplineOverrideOption> _disciplineOptions;

    /// <summary>Points-rule options (default sentinel + every rule) shown in the Points ComboBox.</summary>
    [ObservableProperty]
    private IReadOnlyList<PointsRuleOption> _pointsRuleOptions;

    // The page's shared points-rule list the row's own list was derived from (a one-off "unknown" option may be
    // prepended), so Apply can tell whether the page rebuilt it.
    private IReadOnlyList<PointsRuleOption> _sharedPointsRuleOptions;

    /// <summary>True while <see cref="Apply"/> copies fresh values onto the row; the page skips its save callbacks then.</summary>
    public bool IsApplying { get; private set; }

    /// <summary>
    /// Copies a freshly-read row onto this one without triggering a save. Only the cells whose value changed raise
    /// a property change; the option lists are swapped only when the page rebuilt them (or the day's default
    /// discipline moved), so an open combo keeps its items.
    /// </summary>
    public void Apply(
        GroupDayRow row,
        IReadOnlyList<PointsRuleOption> pointsRuleOptions,
        string courseSetterPlaceholder,
        string courseSetterCategoryPlaceholder)
    {
        IsApplying = true;
        _initialized = false;
        try
        {
            _order = row.Order;
            if (_participantCount != row.ParticipantCount)
            {
                _participantCount = row.ParticipantCount;
                OnPropertyChanged(nameof(ParticipantCountText));
            }

            // The "(default: …)" sentinel names the day's default discipline, so a changed default rebuilds the list;
            // so does a stored override the current list can't show (a plugin switched on or off).
            if (_dayDefaultDiscipline != row.DayDefaultDiscipline
                || DisciplineOptions.All(o => o.Value != row.DisciplineOverride))
            {
                _dayDefaultDiscipline = row.DayDefaultDiscipline;
                DisciplineOptions = BuildDisciplineOptions(row);
            }
            SelectedDiscipline = DisciplineOptions.First(o => o.Value == row.DisciplineOverride);

            if (!ReferenceEquals(_sharedPointsRuleOptions, pointsRuleOptions)
                || PointsRuleOptions.All(o => o.Id != row.PointsRuleId))
            {
                _sharedPointsRuleOptions = pointsRuleOptions;
                var (options, selected) = ResolvePointsRule(pointsRuleOptions, row.PointsRuleId);
                PointsRuleOptions = options;
                SelectedPointsRule = selected;
            }
            else
            {
                SelectedPointsRule = PointsRuleOptions.First(o => o.Id == row.PointsRuleId);
            }

            Name = row.Name;
            CourseOrder = row.CourseOrder;
            ScatterVariantCount = row.ScatterVariantCount;
            ScatterMaxControlCount = row.ScatterMaxControlCount;
            ShowRelayCourseMode(row.CourseMode);
            DistanceText = FormatDecimal(row.DistanceKm);
            ClimbText = FormatInt(row.ClimbMeters);
            RequiredCountText = FormatInt(row.RequiredControlCount);
            TimeLimitText = FormatTime(row.TimeLimitSeconds);
            LegCountText = FormatInt(row.LegCount);
            CourseSetter = row.CourseSetter;
            CourseSetterCategory = row.CourseSetterCategory;
            CourseSetterPlaceholder = courseSetterPlaceholder ?? string.Empty;
            CourseSetterCategoryPlaceholder = courseSetterCategoryPlaceholder ?? string.Empty;
            SelectedRankLevel = RankLevelOptions.First(o => o.Value == row.RankLevel);
            MasterCountText = FormatInt(row.MasterCount);
            MinBirthYearText = FormatInt(row.MinBirthYear);
            MaxBirthYearText = FormatInt(row.MaxBirthYear);
            MinAgeSumText = FormatInt(row.MinAgeSum);
            if (!string.Equals(_neutralLegs, row.NeutralLegs ?? string.Empty, StringComparison.Ordinal))
            {
                _neutralLegs = row.NeutralLegs ?? string.Empty;
                OnPropertyChanged(nameof(NeutralLegsText));
                OnPropertyChanged(nameof(HasNeutralLegs));
            }

            // Same default-penalty rule as the constructor: an unset rogaine penalty shows the default rate.
            var penalty = FormatDecimal(row.PenaltyPerMinute);
            if (penalty.Length == 0 && Strategy.DefaultPenaltyPerMinute is { } rate)
                penalty = FormatDecimal(rate);
            PenaltyText = penalty;

            var maxLate = FormatTime(row.MaxLateSeconds);
            if (maxLate.Length == 0 && Strategy.DefaultMaxLate is { } window)
                maxLate = FormatTime((int)window.TotalSeconds);
            MaxLateText = maxLate;

            var punchInterval = FormatTime(row.PunchIntervalSeconds);
            if (punchInterval.Length == 0 && Strategy.DefaultPunchInterval is { } interval)
                punchInterval = FormatTime((int)interval.TotalSeconds);
            PunchIntervalText = punchInterval;
        }
        finally
        {
            _initialized = true;
            IsApplying = false;
        }
    }

    // "(default: <day default>)" sentinel first, then one option per registered discipline; a stored override with
    // no registered strategy (a missing plugin) still shows as itself.
    private IReadOnlyList<DisciplineOverrideOption> BuildDisciplineOptions(GroupDayRow row)
    {
        IReadOnlyList<DisciplineOverrideOption> options =
        [
            new DisciplineOverrideOption(null, Localization, _strategies.For(row.DayDefaultDiscipline)),
            .. _strategies.All.Select(s => new DisciplineOverrideOption(s, Localization))
        ];
        if (row.DisciplineOverride is { } stored && options.All(o => o.Value != stored))
            options = [.. options, new DisciplineOverrideOption(_strategies.For(stored), Localization)];
        return options;
    }

    // Points-rule options are the shared list [default sentinel + every rule]. Match the stored id; if it no longer
    // exists (rule deleted), prepend a one-off "unknown" option just for this row so the choice still shows rather
    // than silently snapping to default.
    private (IReadOnlyList<PointsRuleOption> Options, PointsRuleOption Selected) ResolvePointsRule(
        IReadOnlyList<PointsRuleOption> shared, Guid? pointsRuleId)
    {
        var match = shared.FirstOrDefault(o => o.Id == pointsRuleId);
        if (match is null && pointsRuleId is { } missingId)
        {
            IReadOnlyList<PointsRuleOption> options = [PointsRuleOption.Unknown(missingId, Localization), .. shared];
            return (options, options[0]);
        }
        return (shared, match ?? shared.First(o => o.Id is null));
    }

    /// <summary>Rank-level options (None / Adult / Junior) shown in the Rank-level ComboBox.</summary>
    public IReadOnlyList<RankLevelOption> RankLevelOptions { get; }

    /// <summary>Effective discipline = the per-group override, or the day default when none is set.</summary>
    public DisciplineId EffectiveDiscipline => SelectedDiscipline.Value ?? _dayDefaultDiscipline;

    private IDisciplineStrategy Strategy => _strategies.For(EffectiveDiscipline);

    /// <summary>True when this is a scatter («розсіювання») group — its discipline is Scatter.</summary>
    public bool IsScatter => Strategy.UsesCourseVariants;

    /// <summary>True when the group runs a relay (teams on consecutive legs) — the page shows the relay settings.</summary>
    public bool IsRelay => Strategy.Competitors == CompetitorModel.TeamWithLegs;

    /// <summary>What the «Етапів» cell shows: the leg count of a relay group, blank for any other.</summary>
    public string LegCountDisplay => IsRelay ? LegCountText : string.Empty;

    /// <summary>The typed leg count when it is a usable one (1…50); null otherwise (not saved).</summary>
    public int? LegCount =>
        int.TryParse((LegCountText ?? string.Empty).Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var n)
        && n is >= 1 and <= 50 ? n : null;

    /// <summary>A relay group's «Етапів» cell holds no usable count (blank, 0, more than 50) — tinted red.</summary>
    public bool LegCountInvalid => IsRelay && LegCount is null;

    /// <summary>Shows a leg count saved elsewhere (the relay settings under the grid) without saving it again.</summary>
    public void ShowLegCount(int legs)
    {
        _showingLegCount = true;
        try
        {
            LegCountText = legs.ToString(CultureInfo.InvariantCulture);
        }
        finally
        {
            _showingLegCount = false;
        }
    }

    partial void OnLegCountTextChanged(string value)
    {
        if (_initialized && !_showingLegCount)
            _requestLegCountSave?.Invoke(this);
    }

    /// <summary>True when the course order is a «mixed» pattern (previewed and validated on the page).</summary>
    public bool UsesCoursePattern => Strategy.UsesCoursePattern;

    /// <summary>
    /// The group runs several courses edited in the bottom table, not its single order: a scatter group (its
    /// variants), or a relay whose legs take named courses (any mode but «одна дистанція групи»).
    /// </summary>
    public bool HasSeveralCourses => GroupCourseChecks.HasSeveralCourses(Strategy, _relayCourseMode);

    /// <summary>
    /// What the grid's course-order cell shows: «(різні)» for a group with several courses (they are edited in the
    /// bottom panel); otherwise the plain course-order string.
    /// </summary>
    public string CourseOrderDisplay => HasSeveralCourses
        ? Localization.Get("Groups.Col.CourseOrder.Several")
        : CourseOrder;

    /// <summary>
    /// Whether the course-order cell is editable inline in the grid. A group with several courses edits them in the
    /// bottom table instead, so its cell is read-only, dimmed and reads «(різні)».
    /// </summary>
    public bool CanEditCourseOrderInline => UsesCourseOrder && !HasSeveralCourses;

    /// <summary>
    /// Read-only count of control points, auto-computed from the course/control list for every
    /// discipline. A group with several courses has no single order — it reports the control count of
    /// its longest course instead.
    /// </summary>
    public string ControlCountText =>
        (HasSeveralCourses ? ScatterMaxControlCount : Strategy.ControlCount(CourseOrder))
            .ToString(CultureInfo.InvariantCulture);

    /// <summary>Shows the relay course mode picked in the settings under the grid (it is saved with them, not with
    /// the row).</summary>
    public void ShowRelayCourseMode(RelayCourseMode mode)
    {
        if (_relayCourseMode == mode)
            return;
        _relayCourseMode = mode;
        RaiseCourseOrderState();
    }

    // Everything that follows whether the single order is in use.
    private void RaiseCourseOrderState()
    {
        OnPropertyChanged(nameof(HasSeveralCourses));
        OnPropertyChanged(nameof(CourseOrderDisplay));
        OnPropertyChanged(nameof(CanEditCourseOrderInline));
        OnPropertyChanged(nameof(ControlCountText));
        RaiseUnknownCodes();
    }

    /// <summary>
    /// Read-only count of participants in this group on this day, computed by the editor service from
    /// the day's participant links and refreshed on each page load.
    /// </summary>
    public string ParticipantCountText =>
        _participantCount.ToString(CultureInfo.InvariantCulture);

    // Per-column relevance for the current effective discipline — drives cell enable/dim in the grid.
    public bool UsesCourseOrder => Strategy.UsesColumn(GroupColumn.CourseOrder);
    public bool UsesRequiredCount => Strategy.UsesColumn(GroupColumn.RequiredControlCount);
    public bool UsesPenalty => Strategy.UsesColumn(GroupColumn.PenaltyPerMinute);
    public bool UsesTimeLimit => Strategy.UsesColumn(GroupColumn.TimeLimit);
    public bool UsesMaxLate => Strategy.UsesColumn(GroupColumn.MaxLate);
    public bool UsesPunchInterval => Strategy.UsesColumn(GroupColumn.PunchInterval);

    // «Віднятий час на перегонах» as stored; set on «Зчитка на фініші → Дистанція ▾», shown read-only here.
    private string _neutralLegs;

    /// <summary>«Віднятий час на перегонах» of the group on the day («45→52, С→31»), blank when none.</summary>
    public string NeutralLegsText => string.Join(", ", NeutralLegList.Parse(_neutralLegs)
        .Select(l => NeutralLegList.Describe(new CourseLeg(l.From, l.To, null, null, [], l.Limit),
            Localization.Get("NeutralLegs.StartMark"), Localization.Get("NeutralLegs.FinishMark"),
            Localization.Get("NeutralLegs.Limit.Format"))));

    public bool HasNeutralLegs => NeutralLegList.Parse(_neutralLegs).Count > 0;

    public GroupDayRow ToRow() => new(
        SettingsId: _settingsId,
        GroupId: _groupId,
        Order: _order,
        Name: (Name ?? string.Empty).Trim(),
        CourseOrder: (CourseOrder ?? string.Empty).Trim(),
        DistanceKm: ParseDecimal(DistanceText),
        DisciplineOverride: SelectedDiscipline.Value,
        DayDefaultDiscipline: _dayDefaultDiscipline,
        TimeLimitSeconds: ParseTime(TimeLimitText),
        RequiredControlCount: ParseInt(RequiredCountText),
        PenaltyPerMinute: ParseDecimal(PenaltyText),
        CourseSetter: (CourseSetter ?? string.Empty).Trim(),
        CourseSetterCategory: (CourseSetterCategory ?? string.Empty).Trim(),
        PointsRuleId: SelectedPointsRule.Id,
        RankLevel: SelectedRankLevel.Value,
        MasterCount: ParseInt(MasterCountText),
        MinBirthYear: ParseInt(MinBirthYearText),
        MaxBirthYear: ParseInt(MaxBirthYearText),
        MaxLateSeconds: ParseTime(MaxLateText),
        PunchIntervalSeconds: ParseTime(PunchIntervalText),
        MinAgeSum: ParseInt(MinAgeSumText),
        ClimbMeters: ParseInt(ClimbText) is >= 0 and var climb ? climb : null);

    partial void OnNameChanged(string value) => QueueSave("Groups.Col.Name");

    partial void OnCourseOrderChanged(string value)
    {
        OnPropertyChanged(nameof(ControlCountText));
        RaiseUnknownCodes();
        QueueSave("Groups.Col.CourseOrder");
    }

    // ── Codes the course names that the day has no control point for (Р: S1/F1 typed without start/finish КП)

    private IReadOnlySet<string> _dayCodes = new HashSet<string>();

    /// <summary>The day's control point codes (start/finish included), set by the page on load.</summary>
    public void SetDayCodes(IReadOnlySet<string> codes)
    {
        _dayCodes = codes;
        RaiseUnknownCodes();
    }

    /// <summary>
    /// Codes in the course order that are not control points of the day — e.g. «S1»/«F» typed while no КП has that code
    /// with type «Старт»/«Фініш». Judging treats such a code as a control nobody can punch: the whole group gets MP.
    /// Blank when the day has no control points yet (nothing to check against) or the group does not use its single
    /// order (a format that ignores it, or several courses checked in the bottom table).
    /// </summary>
    public string UnknownCodes => !CanEditCourseOrderInline
        ? string.Empty
        : string.Join(", ", GroupCourseChecks.UnknownCodes(CourseOrder, _dayCodes));

    public bool HasUnknownCodes => UnknownCodes.Length > 0;

    /// <summary>
    /// «Рівень розрядів» is set, but the group's oldest allowed runner («Не старше (рік)») is younger than 12 in the
    /// day's year: Додаток 90 knows no age category below Ч/Ж 12, so the law gives the group no rank. Only a hint (an
    /// amber cell) — the ranks are still computed.
    /// </summary>
    public bool RankLevelTooYoung =>
        SelectedRankLevel.Value != GroupRankLevel.None
        && ParseInt(MinBirthYearText) is { } oldest
        && _rankYear - oldest < RankQualificationEvaluator.MinRankAge;

    public string RankLevelTooYoungTooltip => RankLevelTooYoung
        ? Localization.Get("Groups.RankLevel.TooYoung")
        : string.Empty;

    public string UnknownCodesTooltip => HasUnknownCodes
        ? string.Format(Localization.Get("Groups.UnknownCodes.Tooltip"), UnknownCodes)
        : string.Empty;

    private void RaiseUnknownCodes()
    {
        OnPropertyChanged(nameof(UnknownCodes));
        OnPropertyChanged(nameof(HasUnknownCodes));
        OnPropertyChanged(nameof(UnknownCodesTooltip));
    }

    partial void OnDistanceTextChanged(string value) => QueueSave("Groups.Col.Distance");
    partial void OnClimbTextChanged(string value) => QueueSave("Groups.Col.Climb");
    partial void OnRequiredCountTextChanged(string value) => QueueSave("Groups.Col.RequiredCount");
    partial void OnPenaltyTextChanged(string value) => QueueSave("Groups.Col.Penalty");
    partial void OnTimeLimitTextChanged(string value) => QueueSave("Groups.Col.TimeLimit");
    partial void OnMaxLateTextChanged(string value) => QueueSave("Groups.Col.MaxLate");
    partial void OnPunchIntervalTextChanged(string value) => QueueSave("Groups.Col.PunchInterval");
    partial void OnCourseSetterChanged(string value)
    {
        // The category hint only applies while the group inherits the course-setter name (see the
        // effective placeholder), so re-evaluate it whenever the name changes.
        OnPropertyChanged(nameof(EffectiveCourseSetterCategoryPlaceholder));
        QueueSave("Groups.Col.CourseSetter");
    }

    partial void OnCourseSetterCategoryChanged(string value) => QueueSave("Groups.Col.CourseSetterCategory");
    partial void OnSelectedPointsRuleChanged(PointsRuleOption value) => QueueSave("Groups.Col.PointsRule");
    partial void OnSelectedRankLevelChanged(RankLevelOption value) => QueueSave("Groups.Col.RankLevel");
    partial void OnMasterCountTextChanged(string value) => QueueSave("Groups.Col.MasterCount");
    partial void OnMinBirthYearTextChanged(string value) => QueueSave("Groups.Col.MinBirthYear");
    partial void OnMaxBirthYearTextChanged(string value) => QueueSave("Groups.Col.MaxBirthYear");
    partial void OnMinAgeSumTextChanged(string value) => QueueSave("Groups.Col.MinAgeSum");

    partial void OnSelectedDisciplineChanged(DisciplineOverrideOption value)
    {
        // The effective discipline changed, so re-evaluate every derived column state.
        OnPropertyChanged(nameof(EffectiveDiscipline));
        OnPropertyChanged(nameof(UsesCourseOrder));
        OnPropertyChanged(nameof(UsesRequiredCount));
        OnPropertyChanged(nameof(UsesPenalty));
        OnPropertyChanged(nameof(UsesTimeLimit));
        OnPropertyChanged(nameof(UsesMaxLate));
        OnPropertyChanged(nameof(UsesPunchInterval));
        OnPropertyChanged(nameof(IsScatter));
        OnPropertyChanged(nameof(IsRelay));
        OnPropertyChanged(nameof(LegCountDisplay));
        OnPropertyChanged(nameof(LegCountInvalid));
        OnPropertyChanged(nameof(UsesCoursePattern));
        RaiseCourseOrderState();

        // Switching to a discipline with a default penalty (rogaine) shows that default when the cell is
        // empty, mirroring the constructor — so a freshly-switched rogaine group reads "1" rather than blank.
        if (PenaltyText.Length == 0 && Strategy.DefaultPenaltyPerMinute is { } rate)
            PenaltyText = FormatDecimal(rate);
        if (MaxLateText.Length == 0 && Strategy.DefaultMaxLate is { } window)
            MaxLateText = FormatTime((int)window.TotalSeconds);
        if (PunchIntervalText.Length == 0 && Strategy.DefaultPunchInterval is { } interval)
            PunchIntervalText = FormatTime((int)interval.TotalSeconds);

        QueueSave("Groups.Col.Discipline");
    }

    private void QueueSave(string columnKey)
    {
        if (_initialized)
            _requestSave(this, columnKey);
    }

    // Time limit (контрольний час) is stored as a count of seconds but edited as hh:mm:ss.
    private static string FormatTime(int? totalSeconds)
    {
        if (totalSeconds is null)
            return string.Empty;

        var t = TimeSpan.FromSeconds(totalSeconds.Value);
        return $"{(int)t.TotalHours:00}:{t.Minutes:00}:{t.Seconds:00}";
    }

    // Accepts "ss", "mm:ss" or "hh:mm:ss" (each part optional/partial), returning total seconds.
    private static int? ParseTime(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var parts = text.Trim().Split(':');
        if (parts.Length > 3)
            return null;

        var seconds = 0;
        foreach (var part in parts)
        {
            // Treat blank groups (e.g. trailing "1:" while typing) as zero.
            var value = part.Length == 0
                ? 0
                : int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var n) ? n : -1;
            if (value < 0)
                return null;

            seconds = seconds * 60 + value;
        }

        return seconds;
    }

    private static string FormatInt(int? value)
        => value?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    private static int? ParseInt(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        return int.TryParse(text.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }

    private static string FormatDecimal(decimal? value)
        => value?.ToString("0.######", CultureInfo.InvariantCulture) ?? string.Empty;

    private static decimal? ParseDecimal(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;

        var normalized = text.Trim().Replace(',', '.');
        return decimal.TryParse(normalized, NumberStyles.Float, CultureInfo.InvariantCulture, out var value)
            ? value
            : null;
    }
}
