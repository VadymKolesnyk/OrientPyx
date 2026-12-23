using OrientPyx.BusinessLogic.Disciplines;
using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// A dashboard quick action — a shortcut to one of the pages most used while running a competition.
/// The dashboard raises <see cref="DashboardViewModel.QuickActionRequested"/> with one of these; the
/// host (MainWindowViewModel) owns the page-open commands and routes it, since the dashboard sits
/// under the shell and has no reference to them.
/// </summary>
public enum DashboardQuickAction
{
    Participants,
    FinishRead,
    Draw,
    StartProtocol,
    Protocols,
    Splits,
    Groups,
    Chips,
    ParticipantsWithoutChip,
    ParticipantsWithoutGroup,
    ParticipantsOnCourse,
    MonitorResults,
    OnlineResults,
    DayReadiness,
    ControlPoints,
}

/// <summary>One step of «Підготовка дня»: a tick or its number, and where a click leads.</summary>
public sealed record DashboardPreparationStep(
    int Number, string Title, string Detail, bool Done, DashboardQuickAction Action)
{
    public bool HasDetail => Detail.Length > 0;
}

/// <summary>One finish-status badge on the «Фінішувало» tile: a language-neutral status code (OK, MP,
/// OVT, DNF, DNS, DSQ) and its count. OK is styled green, the problem codes red (see <see cref="IsOk"/>).</summary>
public sealed class DashboardStatusBadge
{
    public DashboardStatusBadge(FinishStatus status, int count)
    {
        Code = StatusCode(status);
        Count = count;
        IsOk = status == FinishStatus.Ok;
    }

    public string Code { get; }
    public int Count { get; }
    public bool IsOk { get; }

    private static string StatusCode(FinishStatus status) => status switch
    {
        FinishStatus.Ok => "OK",
        FinishStatus.Mp => "MP",
        FinishStatus.Ovt => "OVT",
        FinishStatus.Dnf => "DNF",
        FinishStatus.Dns => "DNS",
        FinishStatus.Dsq => "DSQ",
        _ => "—",
    };
}

/// <summary>
/// The «Панель» dashboard: an overview of the selected competition and the current day with live
/// counts, plus quick-action buttons into the pages used most during a competition.
/// </summary>
public sealed partial class DashboardViewModel : PageViewModelBase
{
    private readonly IDisciplineStrategyProvider _disciplineStrategies;

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IBusyService _busy;

    [ObservableProperty]
    private DashboardInfo _info = new() { HasSelection = false };

    /// <summary>Selectable competition days for the day picker.</summary>
    public ObservableCollection<DayOption> DayOptions { get; } = [];

    /// <summary>«Підготовка дня» until the first finish: control points → groups → participants → chips → starts.</summary>
    public IReadOnlyList<DashboardPreparationStep> PreparationSteps =>
        Info.Preparation.Select((s, i) => new DashboardPreparationStep(
            i + 1,
            Localization.Get("Dashboard.Prepare." + s.Kind),
            s.Done || s.Problems == 0
                ? string.Empty
                : string.Format(System.Globalization.CultureInfo.CurrentCulture, Localization.Get("Dashboard.Prepare.Problems"), s.Problems),
            s.Done,
            s.Kind switch
            {
                PreparationStepKind.ControlPoints => DashboardQuickAction.ControlPoints,
                PreparationStepKind.Groups => DashboardQuickAction.Groups,
                PreparationStepKind.Chips when s.Problems > 0 && Info.WithoutChip > 0 => DashboardQuickAction.ParticipantsWithoutChip,
                PreparationStepKind.Starts => DashboardQuickAction.Draw,
                _ => DashboardQuickAction.Participants
            })).ToList();

    public bool HasPreparationSteps => Info.Preparation.Count > 0;

    /// <summary>Red only when there is somebody to fix.</summary>
    public bool HasWithoutChip => Info.WithoutChip > 0;

    public bool HasWithoutGroup => Info.WithoutGroup > 0;

    /// <summary>Per-status finisher badges shown under the big «Фінішувало» number (OK, MP, OVT, DNF…).</summary>
    public ObservableCollection<DashboardStatusBadge> FinishedBadges { get; } = [];

    [ObservableProperty]
    private DayOption? _selectedDay;

    /// <summary>Day picker is shown only when the competition has more than one day.</summary>
    public bool ShowDaySelector => DayOptions.Count > 1;

    // True while LoadAsync syncs SelectedDay to the session, so the setter does NOT call
    // SetCurrentDayAsync (which would re-raise SessionChanged → LoadAsync in a loop).
    private bool _syncingDay;

    // While the dashboard is the visible page, its live counts (finished / on course / read-outs)
    // must keep up with read-outs streaming in at the finish. LoadAsync alone only runs on open /
    // day-switch, so a user sitting on the page would see frozen tiles. This timer re-loads on an
    // interval; the host (MainWindowViewModel) starts it when the dashboard is shown and stops it
    // when another page takes over, so it never polls the DB in the background.
    private readonly DispatcherTimer _refreshTimer;

    public DashboardViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IBusyService busy,
        IDisciplineStrategyProvider disciplineStrategies,
        IDataChangeBus bus,
        IWorkspaceMode mode)
        : base(localization)
    {
        _disciplineStrategies = disciplineStrategies;
        _editor = editor;
        _session = session;
        _busy = busy;

        // The active competition / day drives every figure here; reload whenever it changes (a day
        // switch, a new selection, or returning to the picker). Hop to the UI thread — SessionChanged
        // may fire off a pool thread.
        _session.SessionChanged += OnSessionChanged;
        // Live data: every figure on the tiles — a broad set, the dashboard sums the whole day up.
        ObserveData(bus, session, mode,
            DataArea.Participants, DataArea.ParticipantDays, DataArea.Readouts, DataArea.Days, DataArea.Groups,
            DataArea.GroupDaySettings, DataArea.Chips, DataArea.Competition, DataArea.Relay,
            // The «Проблеми дня» tile reads the courses, the КП and the additional fields too.
            DataArea.ControlPoints, DataArea.CourseVariants, DataArea.CustomFields);
        // The discipline name + "День N" label are localized; re-raise them on a language switch.
        Localization.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(DisciplineName));
            OnPropertyChanged(nameof(DayLabel));
            OnPropertyChanged(nameof(OnCourseElapsedLabel));
            OnPropertyChanged(nameof(OnCourseLastStartLabel));
            OnPropertyChanged(nameof(ReadinessText));
            OnPropertyChanged(nameof(ReadinessDetail));
            OnPropertyChanged(nameof(HasReadinessDetail));
            OnPropertyChanged(nameof(PreparationSteps));
        };

        // Ticks only while the dashboard is the shown page (see Start/StopAutoRefresh). A short
        // interval keeps the "фінішувало / на дистанції" tiles honest during finish read-out without
        // hammering the event DB — one lightweight recompute a few seconds apart.
        _refreshTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(5) };
        _refreshTimer.Tick += (_, _) => LoadAsync().Forget();

        LoadAsync().Forget();
    }

    /// <summary>
    /// Begin auto-refreshing the live counts (called by the host when the dashboard becomes the
    /// visible page). Reloads once immediately so the tiles are current the moment it is shown, then
    /// on the timer interval.
    /// </summary>
    public void StartAutoRefresh()
    {
        LoadAsync().Forget();
        _refreshTimer.Start();
    }

    /// <summary>Stop auto-refreshing (called by the host when another page takes over).</summary>
    public void StopAutoRefresh() => _refreshTimer.Stop();

    public override string NavKey => "Nav.Dashboard";
    public override string TitleKey => "Page.Dashboard.Title";
    public override string TextKey => "Page.Dashboard.Text";

    // Lucide "layout-dashboard".
    public override string IconData =>
        "M3 3h7v9H3z M14 3h7v5h-7z M14 12h7v9h-7z M3 16h7v5H3z";

    /// <summary>
    /// Raised when a quick-action button is pressed. The host opens the matching page (the dashboard
    /// cannot navigate on its own — see <see cref="DashboardQuickAction"/>).
    /// </summary>
    public event EventHandler<DashboardQuickAction>? QuickActionRequested;

    /// <summary>Localized name of the current day's discipline (вид змагань).</summary>
    public string DisciplineName => DisciplineLabels.Of(_disciplineStrategies.For(Info.CurrentDayDiscipline), Localization);

    /// <summary>"День {N}" header for the current-day card.</summary>
    public string DayLabel => string.Format(Localization.Get("Dashboard.Today.Day"), Info.CurrentDayNumber);

    /// <summary>Earliest start time "hh:mm:ss", or a dash when nothing is drawn yet.</summary>
    public string FirstStartText => FormatStart(Info.FirstStart);

    /// <summary>Latest start time "hh:mm:ss", or a dash when nothing is drawn yet.</summary>
    public string LastStartText => FormatStart(Info.LastStart);

    private static string FormatStart(TimeSpan? value)
    {
        var text = StartTimeFormat.Format(value);
        return text.Length == 0 ? "—" : text;
    }

    /// <summary>The latest drawn start time (per the start protocol) among runners still on course,
    /// as a "hh:mm:ss" clock value, or empty when nobody on course has a drawn start.</summary>
    public string OnCourseLastStartText => StartTimeFormat.Format(Info.LastOnCourseStart);

    /// <summary>The «На дистанції» caption "Останній старт: {hh:mm:ss}" for the last still-out runner,
    /// or empty when nobody on course has a drawn start.</summary>
    public string OnCourseLastStartLabel
    {
        get
        {
            var text = OnCourseLastStartText;
            return text.Length == 0 ? string.Empty
                : string.Format(Localization.Get("Dashboard.Stat.OnCourseLastStart"), text);
        }
    }

    /// <summary>Whether to show the on-course last-start caption.</summary>
    public bool HasOnCourseLastStart => OnCourseLastStartText.Length != 0;

    /// <summary>
    /// How long the last runner still on course has been out — elapsed time since the latest assigned
    /// start among on-course runners, as "h:mm:ss" / "m:ss". Empty when no one is on course or none of
    /// them has a drawn start (nothing meaningful to count from). Recomputed against the wall clock every
    /// time <see cref="LoadAsync"/> reloads on the refresh timer, so it advances while the page is shown.
    /// </summary>
    public string OnCourseElapsedText
    {
        get
        {
            if (Info.LastOnCourseStart is not { } start)
                return string.Empty;

            // Start is a time-of-day; the runner is out today, so compare to the current time-of-day. Guard
            // a start "in the future" (e.g. a late-drawn start whose minute hasn't arrived) as no elapsed.
            var elapsed = DateTime.Now.TimeOfDay - start;
            if (elapsed < TimeSpan.Zero)
                return string.Empty;

            return elapsed.TotalHours >= 1
                ? elapsed.ToString("h\\:mm\\:ss")
                : elapsed.ToString("m\\:ss");
        }
    }

    /// <summary>The «На дистанції» caption "Останній стартував {elapsed} тому", or empty when there is no
    /// elapsed time to show (nobody on course, or no drawn start among them).</summary>
    public string OnCourseElapsedLabel
    {
        get
        {
            var text = OnCourseElapsedText;
            return text.Length == 0 ? string.Empty
                : string.Format(Localization.Get("Dashboard.Stat.OnCourseElapsed"), text);
        }
    }

    /// <summary>Whether to show the on-course elapsed caption.</summary>
    public bool HasOnCourseElapsed => OnCourseElapsedText.Length != 0;

    // ── «Проблеми дня» (the day readiness check): N = errors + warnings — red with an error, amber with warnings only,
    // «Усе готово» in green with none.

    /// <summary>The day's data has an error.</summary>
    public bool ReadinessHasErrors => Info.ReadinessErrors > 0;

    /// <summary>Only warnings.</summary>
    public bool ReadinessHasOnlyWarnings => Info.ReadinessErrors == 0 && Info.ReadinessWarnings > 0;

    private bool ReadinessHasNoProblems => Info.ReadinessErrors == 0 && Info.ReadinessWarnings == 0;

    /// <summary>Nobody is on the day yet, so there is nothing to check: «Ще немає даних» instead of «Усе готово».</summary>
    public bool ReadinessHasNoData => ReadinessHasNoProblems && Info.ParticipantsToday == 0;

    /// <summary>Nothing to fix.</summary>
    public bool ReadinessIsClean => ReadinessHasNoProblems && !ReadinessHasNoData;

    /// <summary>Reminders (not problems): a small line under «Усе готово».</summary>
    public string ReadinessReminderText
    {
        get
        {
            var n = Info.ReadinessInfos;
            if (n == 0)
                return string.Empty;
            var mod10 = n % 10;
            var mod100 = n % 100;
            var form = mod10 == 1 && mod100 != 11 ? "One"
                : mod10 is >= 2 and <= 4 && mod100 is < 12 or > 14 ? "Few"
                : "Many";
            return string.Format(System.Globalization.CultureInfo.CurrentCulture,
                Localization.Get("Dashboard.Stat.Readiness.Reminders." + form), n);
        }
    }

    /// <summary>The tile's second line is shown (problem counts, or the reminders when all is ready).</summary>
    public bool HasReadinessDetail => ReadinessDetail.Length != 0;

    /// <summary>The tile's big text: the problem count, or «Усе готово».</summary>
    public string ReadinessText => ReadinessHasNoData
        ? Localization.Get("Dashboard.Stat.Readiness.NoData")
        : ReadinessIsClean
        ? Localization.Get("Dashboard.Stat.Readiness.None")
        : (Info.ReadinessErrors + Info.ReadinessWarnings).ToString(System.Globalization.CultureInfo.CurrentCulture);

    /// <summary>«помилок X · попереджень Y»; empty with none.</summary>
    public string ReadinessDetail => ReadinessHasNoData
        ? Localization.Get("Dashboard.Stat.Readiness.NoData.Detail")
        : ReadinessIsClean
        ? ReadinessReminderText
        : string.Format(Localization.Get("Dashboard.Stat.Readiness.Detail"), Info.ReadinessErrors, Info.ReadinessWarnings);

    /// <inheritdoc />
    /// <remarks>The tiles are recomputed figures; the day picker keeps its options when the days are unchanged.</remarks>
    protected override Task ReloadAsync(CancellationToken cancellationToken = default) => LoadAsync();

    public async Task LoadAsync()
    {
        Info = await _editor.GetDashboardAsync();
        if (_session.CurrentEvent is not null)
            Services.StartupTimeline.MarkOnce("dashboard of the competition loaded");

        // Sync the day picker to the session (guarded so the SelectedDay setter doesn't switch the day).
        var days = _session.CurrentEvent is null
            ? (IReadOnlyList<EventDay>)[]
            : await _editor.GetDaysAsync();

        _syncingDay = true;
        try
        {
            if (!SameDays(days))
            {
                DayOptions.Clear();
                foreach (var day in days)
                    DayOptions.Add(new DayOption(day, Localization));
            }
            else
            {
                // Same days, so the options are reused (see SameDays) — but they still wrap the
                // entities they were built with. Re-point them at this read, or picking a day would
                // hand the session a stale EventDay (a day closed elsewhere would still read open).
                DayOption.SyncAll(DayOptions, days);
            }

            var current = _session.CurrentDay?.Number;
            SelectedDay = DayOptions.FirstOrDefault(o => o.Number == current) ?? DayOptions.FirstOrDefault();
        }
        finally
        {
            _syncingDay = false;
        }
        OnPropertyChanged(nameof(ShowDaySelector));
    }

    // True when the current options already represent exactly these days (same count and numbers).
    private bool SameDays(IReadOnlyList<EventDay> days)
    {
        if (DayOptions.Count != days.Count)
            return false;
        for (var i = 0; i < days.Count; i++)
            if (DayOptions[i].Number != days[i].Number)
                return false;
        return true;
    }

    // Driven by the day ComboBox; switches the session's day (the guard stops LoadAsync's sync re-entering).
    partial void OnSelectedDayChanged(DayOption? value)
    {
        if (_syncingDay || value?.Day is null)
            return;
        if (_session.CurrentDay?.Number == value.Number)
            return;

        _busy.RunAsync(() => _session.SetCurrentDayAsync(value.Day)).Forget();
    }

    [RelayCommand]
    private Task Refresh() => LoadAsync();

    [RelayCommand]
    private void QuickAction(DashboardQuickAction action)
        => QuickActionRequested?.Invoke(this, action);

    private IReadOnlyList<PreparationStep> _shownPreparation = [];

    partial void OnInfoChanged(DashboardInfo value)
    {
        OnPropertyChanged(nameof(DisciplineName));
        OnPropertyChanged(nameof(DayLabel));
        OnPropertyChanged(nameof(FirstStartText));
        OnPropertyChanged(nameof(LastStartText));
        OnPropertyChanged(nameof(OnCourseElapsedText));
        OnPropertyChanged(nameof(OnCourseElapsedLabel));
        OnPropertyChanged(nameof(HasOnCourseElapsed));
        OnPropertyChanged(nameof(OnCourseLastStartText));
        OnPropertyChanged(nameof(OnCourseLastStartLabel));
        OnPropertyChanged(nameof(HasOnCourseLastStart));
        OnPropertyChanged(nameof(ReadinessHasErrors));
        OnPropertyChanged(nameof(ReadinessHasOnlyWarnings));
        OnPropertyChanged(nameof(ReadinessIsClean));
        OnPropertyChanged(nameof(ReadinessHasNoData));
        OnPropertyChanged(nameof(ReadinessText));
        OnPropertyChanged(nameof(ReadinessDetail));
        OnPropertyChanged(nameof(HasReadinessDetail));
        OnPropertyChanged(nameof(HasPreparationSteps));
        OnPropertyChanged(nameof(HasWithoutChip));
        OnPropertyChanged(nameof(HasWithoutGroup));
        // The page reloads every few seconds: rebuild the step buttons only when something in them changed.
        if (!value.Preparation.SequenceEqual(_shownPreparation))
        {
            _shownPreparation = value.Preparation;
            OnPropertyChanged(nameof(PreparationSteps));
        }

        FinishedBadges.Clear();
        foreach (var s in value.FinishedByStatus)
            FinishedBadges.Add(new DashboardStatusBadge(s.Status, s.Count));
    }

    private void OnSessionChanged(object? sender, EventArgs e)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => OnSessionChanged(sender, e));
            return;
        }

        LoadAsync().Forget();
    }
}
