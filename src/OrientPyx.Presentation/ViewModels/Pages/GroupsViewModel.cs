using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.Plugins.Sdk.Toolkit.Patterns;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.Services.Undo;
using OrientPyx.Presentation.ViewModels.Dialogs;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// Spreadsheet-like groups table for the CURRENT competition day. A group exists at the
/// competition level; its presence here is a per-day attachment. Adding by name reuses an existing
/// group; deleting removes it only from this day (and the group entirely once it runs on no day).
/// Cells auto-save in the background (debounced per row) — no Save button, no busy overlay.
/// </summary>
public sealed partial class GroupsViewModel : PageViewModelBase
{
    private static readonly TimeSpan SaveDebounce = TimeSpan.FromMilliseconds(600);

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IXmlImportFlow _importFlow;
    private readonly IBusyService _busy;
    private readonly IDisciplineStrategyProvider _strategies;
    private readonly IDialogService _dialogs;
    private readonly IIofExportService _iof;
    private readonly Dictionary<Guid, CancellationTokenSource> _saveTimers = new();
    private readonly PendingSaves _pendingSaves = new();

    // Used to debounce the competition-level settings strip (course-setter + default points rule).
    private CancellationTokenSource? _infoSaveCts;

    // The points rules on offer (the catalogue + the competition's own copies), loaded once per LoadAsync and shared
    // across every row's combo.
    private IReadOnlyList<PointsRuleChoice> _pointsRules = [];

    // The current competition metadata being edited by the top settings strip.
    private CompetitionInfo? _info;

    public GroupsViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IXmlImportFlow importFlow,
        IBusyService busy,
        IDisciplineStrategyProvider strategies,
        IDialogService dialogs,
        ITableLayoutStore layoutStore,
        IDayLockService dayLock,
        IDataChangeBus bus,
        IWorkspaceMode mode,
        IUndoHistory undo,
        IIofExportService iof,
        IExportFileSaver fileSaver,
        IToastService toasts)
        : base(localization)
    {
        UseDayLock(dayLock);
        UseUndo(undo);
        LayoutStore = layoutStore;
        _iof = iof;
        FileSaver = fileSaver;
        Toasts = toasts;
        _editor = editor;
        _session = session;
        _importFlow = importFlow;
        _busy = busy;
        _strategies = strategies;
        _dialogs = dialogs;
        Localization.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(SelectedCourseHeader));
            OnPropertyChanged(nameof(RelayCoursesHint));
            RefreshPatternPreview();
            if (SelectedGroup is { } sg && sg.IsScatter)
                ScatterHeader = string.Format(Localization.Get("Groups.Scatter.Header"), sg.ScatterVariantCount);
        };
        // Singleton VM: when the competition/day changes, drop the previous event's rows so the
        // page never shows stale data before it is next opened. The event can be raised on a pool
        // thread (session writes run inside RunAsync), so marshal LoadAsync onto the UI thread.
        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() => OnSessionChangedAsync().Forget());
        // Live data (another station's writes) — see ReloadAsync.
        ObserveData(bus, session, mode,
            DataArea.Groups, DataArea.GroupDaySettings, DataArea.CourseVariants, DataArea.Days, DataArea.ControlPoints, DataArea.Competition, DataArea.Relay, DataArea.AppData);
    }

    /// <summary>Per-competition table-view store; persists this page's table column order/width/visibility.</summary>
    public ITableLayoutStore LayoutStore { get; }

    public override string NavKey => "Nav.Groups";
    public override string TitleKey => "Page.Groups.Title";
    public override string TextKey => "Page.Groups.Text";

    public ObservableCollection<GroupDayRowViewModel> Groups { get; } = [];

    /// <summary>Selectable days for the top-right day picker.</summary>
    public ObservableCollection<DayOption> DayOptions { get; } = [];

    [ObservableProperty]
    private DayOption? _selectedDay;

    /// <summary>Day picker is shown only when the competition has more than one day.</summary>
    public bool ShowDaySelector => DayOptions.Count > 1;

    // ── Competition-level settings (top "Загальні налаштування" strip)
    // These are competition-wide defaults edited above the table: the global course-setter (начальник
    // дистанції, which a group may override per day) and the default points rule (overridable per group).
    // Persisted to CompetitionInfo, debounced. _suppressInfoSave guards the seeding in LoadAsync.

    private bool _suppressInfoSave;

    /// <summary>Whether the top "Загальні налаштування" card is expanded (collapsed by default).</summary>
    [ObservableProperty]
    private bool _isGlobalSettingsExpanded;

    [RelayCommand]
    private void ToggleGlobalSettings() => IsGlobalSettingsExpanded = !IsGlobalSettingsExpanded;

    // ── The day's own discipline («Вид змагань дня»), in the same strip although it belongs to the day the page shows,
    // not to the competition: it is what a group's «Вид змагань» «(за замовчуванням: …)» stands for. The same value as
    // the «Вид змагань» column on «Змагання → Дні». Written at once (a combo — no debounce) through
    // SetDayDisciplineAsync, then the session's day is re-pointed so every page follows.

    // Guards the seeding in LoadCoreAsync so the setter doesn't write back what was just read.
    private bool _seedingDayDiscipline;

    /// <summary>Every registered discipline, plus the day's own when no strategy carries it (a missing plugin).</summary>
    [ObservableProperty]
    private IReadOnlyList<DisciplineTypeOption> _dayDisciplineOptions = [];

    /// <summary>The day's default discipline; null with no day.</summary>
    [ObservableProperty]
    private DisciplineTypeOption? _selectedDayDiscipline;

    /// <summary>Opens the read-only help explaining how to write the «mixed» discipline's order pattern.</summary>
    [RelayCommand]
    private Task ShowCoursePatternHelpAsync() =>
        _dialogs.ShowCoursePatternHelpAsync(new CoursePatternHelpViewModel(Localization));

    /// <summary>
    /// Opens the «перевірити порядок» modal for the selected group's pattern: the operator types a passage
    /// (the КП a runner would punch, in order) and sees whether the pattern accepts it — judged by the same
    /// walk the read-out uses.
    /// </summary>
    [RelayCommand]
    private Task ShowCoursePatternCheckAsync()
    {
        if (SelectedGroup is not { } row)
            return Task.CompletedTask;
        var ends = EndsOf(row.CourseOrder);
        return _dialogs.ShowCoursePatternCheckAsync(
            new CoursePatternCheckViewModel(Localization, row.CourseOrder, ends.StartCode, ends.FinishCode));
    }

    /// <summary>
    /// Opens the «всі варіанти» modal: every concrete passage order the selected group's pattern allows,
    /// with each free-choice block expanded to all its choices and orders.
    /// </summary>
    [RelayCommand]
    private Task ShowCoursePatternVariantsAsync()
    {
        if (SelectedGroup is not { } row)
            return Task.CompletedTask;
        var ends = EndsOf(row.CourseOrder);
        return _dialogs.ShowCoursePatternVariantsAsync(
            new CoursePatternVariantsViewModel(Localization, row.CourseOrder, ends.StartCode, ends.FinishCode));
    }

    /// <summary>Competition-wide course-setter name (начальник дистанції). A group may override it per day.</summary>
    [ObservableProperty]
    private string _defaultCourseSetter = string.Empty;

    /// <summary>Optional judge category for the competition-wide course-setter.</summary>
    [ObservableProperty]
    private string _defaultCourseSetterCategory = string.Empty;

    /// <summary>Options for the competition default points rule: a "(none)" sentinel + every rule.</summary>
    public ObservableCollection<PointsRuleOption> DefaultPointsRuleOptions { get; } = [];

    /// <summary>The selected competition-wide default points rule (null id option = no default).</summary>
    [ObservableProperty]
    private PointsRuleOption? _selectedDefaultPointsRule;

    // The row whose course / control list is shown in the bottom editor. Null when nothing is
    // selected, which dims the editor and shows a hint instead.
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(SelectedCourseHeader))]
    [NotifyPropertyChangedFor(nameof(HasSelectedGroup))]
    private GroupDayRowViewModel? _selectedGroup;

    /// <summary>True when a group is selected, so the bottom course editor is enabled.</summary>
    public bool HasSelectedGroup => SelectedGroup is not null;

    /// <summary>Caption above the bottom course editor — names the selected group, or prompts.</summary>
    public string SelectedCourseHeader => SelectedGroup is { } row
        ? string.Format(
            Localization.Get("Groups.SelectedCourse"),
            string.IsNullOrWhiteSpace(row.Name) ? "—" : row.Name)
        : Localization.Get("Groups.SelectedCourse.None");

    // ── «Mixed» course-order pattern live preview
    // Only meaningful when the selected group's effective discipline is Mixed: the order field is then a
    // pattern, so we parse it on every keystroke and show either the normalized "S … F" order (valid) or
    // the first structural error (invalid). The course's own start/finish (CourseEnds — the boxes its order names,
    // else the day's first ones) label the S/F markers and are never read as controls, whatever they are called.

    private IReadOnlyList<ControlPoint> _controlPoints = [];

    // The day's control point codes (start/finish included) — a course naming any other code shows red.
    private IReadOnlySet<string> _dayCodes = new HashSet<string>();

    private CourseEnds EndsOf(string? courseOrder) => CourseEnds.Of(courseOrder, _controlPoints);

    /// <summary>True when the selected group runs the «mixed» discipline, so the pattern preview shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCoursePatternPreview))]
    private bool _isPatternPreviewVisible;

    /// <summary>The preview line under the course box — not under a courses table (a relay's named / leg courses),
    /// which checks each row itself; the group's own course is not run then.</summary>
    public bool ShowCoursePatternPreview => IsPatternPreviewVisible && !IsScatterEditorVisible;

    /// <summary>True when the current pattern parsed without a structural error (drives the ✔/✖ glyph).</summary>
    [ObservableProperty]
    private bool _isPatternValid = true;

    /// <summary>The normalized order ("S … F") when valid, or the localized error message when invalid.</summary>
    [ObservableProperty]
    private string _patternPreviewText = string.Empty;

    // ── Scatter («розсіювання») variants editor (bottom panel)
    // Shown only when the selected group's effective discipline is Scatter: the group has several valid
    // orders (variants), edited here as a Код / Дистанція table. Each edit debounces a background save that
    // replaces the group's variant set; the grid row's count and longest course are kept live off it.

    private CancellationTokenSource? _scatterSaveCts;
    // Guards the save trigger while LoadCourseVariants seeds the rows.
    private bool _suppressScatterSave;
    // The group whose variants are currently loaded into the editor (so a save targets the right group even
    // after the selection changed).
    private Guid? _scatterGroupId;

    /// <summary>True when the selected group runs the scatter discipline, so the variants editor shows.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowCoursePatternPreview))]
    private bool _isScatterEditorVisible;

    /// <summary>The variants table edits a relay group's named leg courses (Р-40) rather than scatter orders.</summary>
    [ObservableProperty]
    private bool _isRelayCoursesEditor;

    /// <summary>The relay courses table shows the «Етап» column («своя на кожен етап»): the same rows as in every
    /// other mode, each also naming the leg it is run on. The view switches the table's columns on it.</summary>
    [ObservableProperty]
    private bool _isLegColumnVisible;

    /// <summary>The hint above the relay courses table: named courses, or courses by leg.</summary>
    public string RelayCoursesHint =>
        Localization.Get(IsLegColumnVisible ? "Groups.Relay.Legs.Hint" : "Groups.Relay.Courses.Hint");

    /// <summary>«Своя на кожен етап»: the legs no course is marked for («Етапи без дистанції: 2, 3»); blank when every
    /// leg has one or the column is hidden.</summary>
    [ObservableProperty]
    private string _legsWithoutCourseText = string.Empty;

    public bool HasLegsWithoutCourse => LegsWithoutCourseText.Length > 0;

    partial void OnLegsWithoutCourseTextChanged(string value) => OnPropertyChanged(nameof(HasLegsWithoutCourse));

    partial void OnIsLegColumnVisibleChanged(bool value)
    {
        OnPropertyChanged(nameof(RelayCoursesHint));
        RefreshLegChecks();
    }

    // «Своя на кожен етап»: marks a row whose leg is missing or past the leg count, and lists the legs left without a
    // course. Clears both when the «Етап» column is hidden.
    private void RefreshLegChecks()
    {
        int? legCount = IsLegColumnVisible ? RelayLegRowCount() : null;
        foreach (var v in CourseVariants)
            v.LegProblem = legCount is not { } max ? string.Empty
                : v.Leg is { } leg ? leg > max ? string.Format(Localization.Get("Groups.Relay.Legs.NoSuchLeg"), max) : string.Empty
                : v.CourseOrder.Trim().Length > 0 ? Localization.Get("Groups.Relay.Legs.NoLeg")
                : string.Empty;

        if (legCount is not { } count)
        {
            LegsWithoutCourseText = string.Empty;
            return;
        }
        var covered = CourseVariants
            .Where(v => v.CourseOrder.Trim().Length > 0 && v.Leg is not null)
            .Select(v => v.Leg!.Value)
            .ToHashSet();
        var missing = Enumerable.Range(1, count).Where(l => !covered.Contains(l)).ToList();
        LegsWithoutCourseText = missing.Count == 0
            ? string.Empty
            : string.Format(Localization.Get("Groups.Relay.Legs.Missing"),
                string.Join(", ", missing.Select(l => l.ToString(CultureInfo.InvariantCulture))));
    }

    /// <summary>Caption above the scatter variants editor, e.g. «Варіанти розсіювання — 2».</summary>
    [ObservableProperty]
    private string _scatterHeader = string.Empty;

    /// <summary>The editable scatter variant rows for the selected group (Код + Дистанція).</summary>
    public ObservableCollection<CourseVariantRowViewModel> CourseVariants { get; } = [];

    /// <summary>True when the selected scatter group has no variants yet (shows the empty hint).</summary>
    public bool HasNoCourseVariants => CourseVariants.Count == 0;

    // Rebuilds the scatter editor from the selected group. Hidden (and cleared) unless the selected group is
    // a scatter-discipline group; otherwise loads its variants off the DB into editable rows.
    private async Task RefreshScatterEditorAsync()
    {
        var row = SelectedGroup;
        // A relay group whose legs take named courses (Р-40) edits them in the same table, in every such mode — «своя
        // на кожен етап» only shows the «Етап» column.
        var relayCourses = row is { IsRelay: true } && _relayNamedCourses;
        if (row is null || !(row.IsScatter || relayCourses))
        {
            ClearCourseVariants();
            _scatterGroupId = null;
            IsScatterEditorVisible = false;
            IsRelayCoursesEditor = false;
            IsLegColumnVisible = false;
            OnPropertyChanged(nameof(HasNoCourseVariants));
            return;
        }

        // Another group's variants are replaced outright; the same group's are merged below.
        if (_scatterGroupId != row.GroupId)
            ClearCourseVariants();

        IsScatterEditorVisible = true;
        IsRelayCoursesEditor = relayCourses;
        IsLegColumnVisible = relayCourses && IsRelayPerLeg;
        _scatterGroupId = row.GroupId;
        ScatterHeader = string.Format(Localization.Get("Groups.Scatter.Header"), row.ScatterVariantCount);

        var variants = await _editor.GetCourseVariantsAsync(row.GroupId);
        // A newer refresh (another group, or the course mode switched meanwhile) owns the table now.
        if (!ReferenceEquals(SelectedGroup, row) || IsRelayCoursesEditor != relayCourses)
            return;

        // Variants have no id of their own, so the rows are matched by position: a live refresh of the same group
        // rewrites only the cells that changed instead of rebuilding the table.
        _suppressScatterSave = true;
        try
        {
            RowSync.Sync(CourseVariants, variants.Select((v, i) => (Index: i, Variant: v)).ToList(),
                itemKey: item => item.Index,
                rowKey: vm => CourseVariants.IndexOf(vm),
                create: item => NewCourseVariantRow(item.Variant.Code, item.Variant.CourseOrder, item.Variant.Leg),
                update: (vm, item) => vm.Apply(item.Variant.Code, item.Variant.CourseOrder, item.Variant.Leg),
                removed: vm => vm.Changed -= OnScatterRowChanged);
        }
        finally
        {
            _suppressScatterSave = false;
        }

        OnPropertyChanged(nameof(HasNoCourseVariants));
        RefreshLegChecks();
    }

    private CourseVariantRowViewModel NewCourseVariantRow(string code, string courseOrder, int? leg)
    {
        var vm = new CourseVariantRowViewModel(code, courseOrder, leg, DescribeVariant);
        vm.Changed += OnScatterRowChanged;
        return vm;
    }

    // Detaches the variant rows' change handlers and empties the editor.
    private void ClearCourseVariants()
    {
        foreach (var v in CourseVariants)
            v.Changed -= OnScatterRowChanged;
        CourseVariants.Clear();
    }

    [RelayCommand]
    private void AddScatterVariant()
    {
        // «Своя на кожен етап»: a new course goes to the first leg without one.
        int? leg = null;
        if (IsLegColumnVisible)
        {
            var used = CourseVariants.Where(v => v.Leg is not null).Select(v => v.Leg!.Value).ToHashSet();
            var free = Enumerable.Range(1, RelayLegRowCount()).FirstOrDefault(l => !used.Contains(l));
            leg = free > 0 ? free : null;
        }
        var added = NewCourseVariantRow(string.Empty, string.Empty, leg);
        CourseVariants.Add(added);
        OnPropertyChanged(nameof(HasNoCourseVariants));
        RefreshLegChecks();
        QueueScatterSave(Localization.Get("Groups.Scatter.Add").TrimStart('+', ' '));
        ShowAddedRow(added);
    }

    [RelayCommand]
    private void RemoveScatterVariant(CourseVariantRowViewModel? row)
    {
        if (row is null)
            return;
        row.Changed -= OnScatterRowChanged;
        CourseVariants.Remove(row);
        OnPropertyChanged(nameof(HasNoCourseVariants));
        RefreshLegChecks();
        QueueScatterSave(string.Format(Localization.Get("Undo.Label.DeleteRow"),
            string.IsNullOrWhiteSpace(row.Code) ? "—" : row.Code.Trim()));
    }

    private void OnScatterRowChanged()
    {
        RefreshLegChecks();
        QueueScatterSave();
    }

    // label: the undo step's label outside a cell edit (a cell's own session or a paste names it otherwise).
    private void QueueScatterSave(string? label = null)
    {
        if (_suppressScatterSave || _scatterGroupId is null)
            return;

        // The courses table is a table (one undo step per edit), whichever editor it serves — scatter variants or a
        // relay's named courses.
        var groupName = Groups.FirstOrDefault(g => g.GroupId == _scatterGroupId)?.Name;
        var step = CaptureUndo(label ?? string.Format(Localization.Get("Undo.Label.Edit"),
            string.IsNullOrWhiteSpace(groupName) ? "—" : groupName.Trim()));

        // Snapshot the editor rows now (UI thread): when the debounce ends the table may already show another group.
        // The leg goes with every row, the «Етап» column shown or not — another mode keeps it for the next switch.
        var rows = CourseVariants
            .Select(v => new CourseVariantRow(v.Code, v.CourseOrder, v.Leg))
            .ToList();

        _scatterSaveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _scatterSaveCts = cts;
        _pendingSaves.Track(SaveScatterDebouncedAsync(_scatterGroupId.Value, rows, step, cts.Token));
    }

    private async Task SaveScatterDebouncedAsync(
        Guid groupId, IReadOnlyList<CourseVariantRow> rows, UndoEntry? step, CancellationToken token)
    {
        try
        {
            await Task.Delay(SaveDebounce, token);

            await RunUndoAsync(step, () => _editor.SaveCourseVariantsAsync(groupId, rows, token));

            // Keep the grid row's variant count in sync with the saved (non-blank) count, and its control-count
            // cell with the LONGEST variant (that's what a group with several courses reports there).
            var kept = rows
                .Where(r => !string.IsNullOrWhiteSpace(r.Code) || !string.IsNullOrWhiteSpace(r.CourseOrder))
                .ToList();
            var count = kept.Count;
            var maxControls = kept.Count > 0 ? kept.Max(r => CourseOrder.CountCourseControls(r.CourseOrder)) : 0;
            var target = Groups.FirstOrDefault(g => g.GroupId == groupId);
            if (target is not null)
            {
                target.ScatterVariantCount = count;
                target.ScatterMaxControlCount = maxControls;
                if (ReferenceEquals(target, SelectedGroup))
                    ScatterHeader = string.Format(Localization.Get("Groups.Scatter.Header"), count);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    // Recomputes the pattern preview from the selected group's course order. No-op (hidden) unless the
    // selected group is a mixed-discipline group.
    private void RefreshPatternPreview()
    {
        var row = SelectedGroup;
        if (row is null || !row.UsesCoursePattern)
        {
            IsPatternPreviewVisible = false;
            IsPatternValid = true;
            PatternPreviewText = string.Empty;
            return;
        }

        IsPatternPreviewVisible = true;
        var ends = EndsOf(row.CourseOrder);
        var pattern = CoursePattern.Parse(row.CourseOrder, ends.StartCode, ends.FinishCode);
        IsPatternValid = pattern.IsValid;
        PatternPreviewText = pattern.IsValid
            ? pattern.NormalizedOrder()
            : DescribeError(pattern.Errors[0]);
    }

    // The validation cell of a course variant (Р-40): «✓» for a valid order / pattern, else the first error.
    private string DescribeVariant(string courseOrder)
    {
        if (string.IsNullOrWhiteSpace(courseOrder))
            return string.Empty;
        var ends = EndsOf(courseOrder);
        var pattern = CoursePattern.Parse(courseOrder, ends.StartCode, ends.FinishCode);
        return pattern.IsValid ? "✓" : "✕ " + DescribeError(pattern.Errors[0]);
    }

    // Maps a parse error to a localized, human-readable message (with the offending token spliced in).
    private string DescribeError(CoursePatternError error) =>
        string.Format(Localization.Get(CoursePatternErrors.KeyOf(error.Kind)), error.Token);

    // Type-specific columns are shown only when at least one row's effective discipline uses them.
    // (Course order, control count and time limit are used by every discipline, so they have no toggle.)
    public bool ShowRequiredCountColumn => Groups.Any(r => r.UsesRequiredCount);
    public bool ShowPenaltyColumn => Groups.Any(r => r.UsesPenalty);
    public bool ShowMaxLateColumn => Groups.Any(r => r.UsesMaxLate);

    /// <summary>«Інтервал відмітки» shows while some group is a rogaine.</summary>
    public bool ShowPunchIntervalColumn => Groups.Any(r => r.UsesPunchInterval);
    public bool ShowLegCountColumn => Groups.Any(r => r.IsRelay);
    public bool ShowNeutralLegsColumn => Groups.Any(r => r.HasNeutralLegs);

    /// <summary>Raised when the set of visible type-specific columns may have changed; the view
    /// re-applies column visibility in response (columns live outside the visual tree).</summary>
    public event EventHandler? ColumnsChanged;

    // True while LoadAsync syncs SelectedDay to the session, so the setter does NOT call
    // SetCurrentDayAsync (which would re-raise SessionChanged → LoadAsync in a loop).
    private bool _syncingDay;

    /// <inheritdoc />
    protected override async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        // Pending saves (rows, the scatter editor, the course-setter defaults) finish first: LoadAsync cancels
        // them, which is right for a session switch but would drop the operator's last edit here. The fresh rows
        // are merged into the existing ones (RowSync), so the selected group — and its course / scatter / relay
        // editors — stay put; the editors are refreshed in place since the selection setter does not re-run.
        await _pendingSaves.WaitAsync();
        await LoadCoreAsync(merge: true);
        if (SelectedGroup is { } selected)
        {
            if (Groups.Contains(selected))
            {
                RefreshPatternPreview();
                // Awaited: after an undo the courses table must show what was put back before the next edit, or that
                // edit would save the whole set as it was (the history awaits this reload).
                await RefreshScatterEditorAsync();
                await RefreshRelayEditorAsync();
            }
            else
            {
                SelectedGroup = null;
            }
        }
    }

    // ── Undo (Ctrl+Z / Ctrl+Y): one history per day — the day the page shows is the session's. The table's cells, the
    // course box under it and the courses table are undoable; the settings strips (competition defaults above, the
    // relay settings under the table) are forms and are not (§10 of the undo plan), nor are the imports.

    /// <inheritdoc />
    public override Guid? UndoDayId => _session.CurrentDay?.Id;

    /// <inheritdoc />
    public override Task FlushPendingWritesAsync() => _pendingSaves.WaitAsync();

    /// <summary>The undo label of the course box under the table («Порядок / список КП — Ж21»); the view opens an edit
    /// session with it while the box has focus.</summary>
    public string CourseOrderUndoLabel() => UndoLabel("Groups.Col.CourseOrder", SelectedGroup?.Name);

    /// <summary>Reloads the groups for the current day. Called when the page is shown.</summary>
    public async Task LoadAsync()
    {
        CancelAllTimers();
        await LoadCoreAsync(merge: false);
    }

    // What the rows were read for: the competition, the day and the registered disciplines. A SessionChanged that keeps
    // all three (the day's own row changed — its discipline chosen above or on «Дні», its lock) merges the rows in
    // place, so the selected group and its editors stay; another competition or day, or a plugin switched on or off
    // (the type dropdowns change), rebuilds the table.
    private (string? Event, Guid? Day, string Disciplines) _loadedFor;

    private (string? Event, Guid? Day, string Disciplines) SessionKey()
        => (_session.CurrentEvent?.FolderPath, _session.CurrentDay?.Id, DisciplineTypeOption.RegisteredKey(_strategies));

    private Task OnSessionChangedAsync()
        => _loadedFor.Day is not null && _loadedFor == SessionKey() ? ReloadAsync() : LoadAsync();

    // Reads the day and either rebuilds the rows (first open / session switch) or merges them in place.
    private async Task LoadCoreAsync(bool merge)
    {
        var loadingFor = SessionKey();
        // Both BD reads run off the UI thread; every collection/property write below happens
        // afterwards on the UI thread (SQLite has no real async I/O, so this can't stay inline).
        var hasDay = _session.CurrentDay is not null;
        var (days, rows, rules, info, controlPoints) = await _busy.RunAsync(async () =>
        {
            var d = await _editor.GetDaysAsync();
            var r = hasDay ? await _editor.GetGroupDayRowsAsync() : (IReadOnlyList<GroupDayRow>)[];
            var p = await _editor.GetPointsRuleChoicesAsync();
            var i = await _editor.GetInfoAsync();
            var cp = hasDay ? await _editor.GetControlPointsAsync() : (IReadOnlyList<ControlPoint>)[];
            return (d, r, p, i, cp);
        });

        // The day's control points — each course's own start/finish box labels its pattern preview's S … F markers
        // (falls back to "S"/"F" when a day has none set).
        _controlPoints = controlPoints;
        // Every code of the day, so a course naming a code that is no КП (S1/F typed without start/finish boxes)
        // shows red before it turns the whole group MP.
        _dayCodes = GroupCourseChecks.DayCodes(controlPoints);

        // The rule set is the one input the shared option lists are built from: a merge keeps the lists (and so
        // every row's combo items) while it is unchanged.
        var sameRules = merge && SameRules(rules);
        _pointsRules = rules;
        _info = info;

        if (!merge)
        {
            foreach (var existing in Groups)
                existing.PropertyChanged -= OnRowPropertyChanged;
            Groups.Clear();
            SelectedGroup = null;
        }

        _syncingDay = true;
        try
        {
            // Rebuild the options only when the day set actually changed; otherwise keep the
            // existing DayOption instances so the ComboBox's SelectedItem stays a valid reference
            // (a fresh list would leave the picker showing nothing after a day switch).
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
        RefreshDayLock();
        _loadedFor = loadingFor;

        SeedCompetitionSettings(rebuildOptions: !sameRules);
        SeedDayDiscipline(days.FirstOrDefault(d => d.Id == loadingFor.Day));

        // One shared per-group options list for this load (default sentinel + every rule). Kept across a merge
        // while the rules are the same — only the "(default: …)" sentinel's name follows the competition default.
        if (sameRules)
        {
            var name = RuleName(_info?.DefaultPointsRuleId);
            foreach (var option in _rowPointsRuleOptions)
                if (option.Id is null)
                    option.UpdateDefaultName(name);
        }
        else
        {
            _rowPointsRuleOptions = BuildRowPointsRuleOptions();
        }

        var showRequired = ShowRequiredCountColumn;
        var showPenalty = ShowPenaltyColumn;
        var showMaxLate = ShowMaxLateColumn;
        var showPunchInterval = ShowPunchIntervalColumn;
        var showLegs = ShowLegCountColumn;
        var showNeutral = ShowNeutralLegsColumn;
        var courseSetter = (DefaultCourseSetter ?? string.Empty).Trim();
        var courseSetterCategory = (DefaultCourseSetterCategory ?? string.Empty).Trim();
        RowSync.Sync(Groups, rows,
            itemKey: row => row.SettingsId,
            rowKey: row => row.Id,
            create: CreateRow,
            update: (vm, row) => vm.Apply(row, _rowPointsRuleOptions, courseSetter, courseSetterCategory),
            removed: vm => vm.PropertyChanged -= OnRowPropertyChanged);
        foreach (var group in Groups)
            group.SetDayCodes(_dayCodes);

        // A column rebuild repaints the whole grid, so a merge raises it only when the visible set moved.
        if (!merge || showRequired != ShowRequiredCountColumn || showPenalty != ShowPenaltyColumn
            || showMaxLate != ShowMaxLateColumn || showPunchInterval != ShowPunchIntervalColumn || showLegs != ShowLegCountColumn
            || showNeutral != ShowNeutralLegsColumn)
            RaiseColumnVisibility();
    }

    // True when the loaded rule set (ids, names and origin, in order) is the one the option lists were built from.
    private bool SameRules(IReadOnlyList<PointsRuleChoice> rules)
    {
        if (_pointsRules.Count != rules.Count)
            return false;
        for (var i = 0; i < rules.Count; i++)
            if (_pointsRules[i].Rule.Id != rules[i].Rule.Id
                || _pointsRules[i].Rule.Name != rules[i].Rule.Name
                || _pointsRules[i].IsCompetitionCopy != rules[i].IsCompetitionCopy)
                return false;
        return true;
    }

    // The shared per-group points-rule options for the current load (rebuilt each LoadAsync).
    private IReadOnlyList<PointsRuleOption> _rowPointsRuleOptions = [];

    // Name of a points rule by id, or null when unset/unknown — used to label the per-group "(default: …)"
    // sentinel and the competition default combo.
    private string? RuleName(Guid? id) =>
        id is { } gid ? _pointsRules.FirstOrDefault(r => r.Rule.Id == gid)?.Rule.Name : null;

    // Fills the top settings strip from the loaded CompetitionInfo, and (re)builds both the competition
    // default-rule options and the seed for each row's per-group options. Guarded so the property setters
    // don't trigger a save while we seed.
    private void SeedCompetitionSettings(bool rebuildOptions)
    {
        _suppressInfoSave = true;
        try
        {
            DefaultCourseSetter = _info?.CourseSetter ?? string.Empty;
            DefaultCourseSetterCategory = _info?.CourseSetterCategory ?? string.Empty;

            // Competition default combo: a plain "немає" option (no default rule, stored as null) + every rule.
            // Rebuilt only when the rule set changed (a merge keeps the combo's items).
            if (rebuildOptions)
            {
                DefaultPointsRuleOptions.Clear();
                DefaultPointsRuleOptions.Add(PointsRuleOption.None(Localization, explicitChoice: false));
                foreach (var choice in _pointsRules)
                    DefaultPointsRuleOptions.Add(ToOption(choice));
            }

            var defId = _info?.DefaultPointsRuleId;
            var match = DefaultPointsRuleOptions.FirstOrDefault(o => o.Id == defId);
            if (match is null && defId is { } missing)
            {
                DefaultPointsRuleOptions.Insert(0, PointsRuleOption.Unknown(missing, Localization));
                match = DefaultPointsRuleOptions[0];
            }
            SelectedDefaultPointsRule = match ?? DefaultPointsRuleOptions.FirstOrDefault(o => o.Id is null);
        }
        finally
        {
            _suppressInfoSave = false;
        }
    }

    // Shows the day's stored discipline in the strip. The option list is rebuilt only when the registered disciplines
    // or a value they lack (a missing plugin) call for it, so an open combo keeps its items across a merge.
    private void SeedDayDiscipline(EventDay? day)
    {
        _seedingDayDiscipline = true;
        try
        {
            if (day is null)
            {
                SelectedDayDiscipline = null;
                return;
            }

            var value = day.DefaultDiscipline;
            var expected = _strategies.All.Select(s => s.Id).ToList();
            if (expected.All(id => id != value))
                expected.Add(value);
            if (!DayDisciplineOptions.Select(o => o.Value).SequenceEqual(expected))
                DayDisciplineOptions = DisciplineTypeOption.ListFor(_strategies, Localization, value);
            SelectedDayDiscipline = DayDisciplineOptions.First(o => o.Value == value);
        }
        finally
        {
            _seedingDayDiscipline = false;
        }
    }

    partial void OnSelectedDayDisciplineChanged(DisciplineTypeOption? value)
    {
        if (_seedingDayDiscipline || value is null || _session.CurrentDay is not { } day
            || day.DefaultDiscipline == value.Value)
            return;

        _pendingSaves.Track(SaveDayDisciplineAsync(day.Id, value.Value));
    }

    private async Task SaveDayDisciplineAsync(Guid dayId, DisciplineId discipline)
    {
        EventDay? updated;
        try
        {
            updated = await Task.Run(() => _editor.SetDayDisciplineAsync(dayId, discipline, CancellationToken.None));
        }
        catch
        {
            // Refused (the day was closed meanwhile, e.g. on another station) or failed: the strip shows the stored
            // value again.
            updated = null;
        }

        // The session caches the day (incl. its DefaultDiscipline) and every page reads it from there: re-pointing it
        // raises SessionChanged, which merges this page's rows — each group's «(за замовчуванням: …)», its enabled
        // cells and the type-specific columns follow the new day discipline.
        if (updated is not null)
            _session.UpdateCurrentDay(updated);
        else
            await LoadCoreAsync(merge: true);
    }

    // Builds the shared per-group points-rule options: a "(default: <competition default name>)" sentinel,
    // an explicit "немає" (no rule, ignore the default), then every rule. Rebuilt per LoadAsync so it
    // reflects the current rule set and default name.
    private IReadOnlyList<PointsRuleOption> BuildRowPointsRuleOptions()
    {
        var options = new List<PointsRuleOption>
        {
            PointsRuleOption.Default(Localization, RuleName(_info?.DefaultPointsRuleId)),
            PointsRuleOption.None(Localization, explicitChoice: true)
        };
        options.AddRange(_pointsRules.Select(ToOption));
        return options;
    }

    private PointsRuleOption ToOption(PointsRuleChoice choice)
        => PointsRuleOption.ForRule(choice.Rule.Id, choice.Rule.Name, Localization, choice.IsCompetitionCopy);

    // Builds a row VM wired with the discipline provider and a watch on its discipline so the grid's
    // column visibility refreshes when a group's effective type changes.
    private GroupDayRowViewModel CreateRow(GroupDayRow row)
    {
        var vm = new GroupDayRowViewModel(
            row, Localization, _strategies, _rowPointsRuleOptions,
            (DefaultCourseSetter ?? string.Empty).Trim(),
            (DefaultCourseSetterCategory ?? string.Empty).Trim(),
            RequestRowSave,
            RequestLegCountSave,
            rankYear: _session.CurrentDay?.Date?.Year);
        vm.PropertyChanged += OnRowPropertyChanged;
        return vm;
    }

    private void OnRowPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // A row being applied by a live refresh: the column set is checked once after the whole sync, and the
        // selected group's editors are refreshed there too.
        if (sender is GroupDayRowViewModel { IsApplying: true })
            return;

        if (e.PropertyName == nameof(GroupDayRowViewModel.EffectiveDiscipline))
            RaiseColumnVisibility();

        // Keep the bottom editor's caption in sync while the selected group is being renamed in-grid.
        if (e.PropertyName == nameof(GroupDayRowViewModel.Name) && ReferenceEquals(sender, SelectedGroup))
            OnPropertyChanged(nameof(SelectedCourseHeader));

        // Live-update the «mixed» pattern preview as the selected group's order is typed or its
        // discipline is switched.
        if (ReferenceEquals(sender, SelectedGroup)
            && e.PropertyName is nameof(GroupDayRowViewModel.CourseOrder)
                or nameof(GroupDayRowViewModel.EffectiveDiscipline))
            RefreshPatternPreview();

        // Show/hide the scatter variants editor when the selected group's discipline switches to/from Scatter.
        if (ReferenceEquals(sender, SelectedGroup)
            && e.PropertyName == nameof(GroupDayRowViewModel.EffectiveDiscipline))
        {
            _ = RefreshScatterEditorAsync();
            _ = RefreshRelayEditorAsync();
        }
    }

    // Refresh the previews/editors whenever the selected group changes.
    partial void OnSelectedGroupChanged(GroupDayRowViewModel? value)
    {
        // The relay's named-courses flag belongs to the previous group until its settings reload.
        _relayNamedCourses = false;
        RefreshPatternPreview();
        _ = RefreshScatterEditorAsync();
        _ = RefreshRelayEditorAsync();
    }

    private void RaiseColumnVisibility()
    {
        OnPropertyChanged(nameof(ShowRequiredCountColumn));
        OnPropertyChanged(nameof(ShowPenaltyColumn));
        OnPropertyChanged(nameof(ShowMaxLateColumn));
        OnPropertyChanged(nameof(ShowPunchIntervalColumn));
        OnPropertyChanged(nameof(ShowLegCountColumn));
        OnPropertyChanged(nameof(ShowNeutralLegsColumn));
        ColumnsChanged?.Invoke(this, EventArgs.Empty);
    }

    // True when the current options already represent exactly these days (same count and numbers,
    // in order), so the list can be reused instead of rebuilt.
    private bool SameDays(IReadOnlyList<EventDay> days)
    {
        if (DayOptions.Count != days.Count)
            return false;
        for (var i = 0; i < days.Count; i++)
            if (DayOptions[i].Number != days[i].Number)
                return false;
        return true;
    }

    // Driven by the day ComboBox. Switching the session's day re-raises SessionChanged, which
    // reloads this page; the _syncingDay guard stops LoadAsync's reassignment from re-entering.
    partial void OnSelectedDayChanged(DayOption? value)
    {
        if (_syncingDay || value?.Day is null)
            return;
        if (_session.CurrentDay?.Number == value.Number)
            return;

        _ = SwitchDayAsync(value.Day);
    }

    private async Task SwitchDayAsync(EventDay day)
    {
        // The edits still waiting for their debounce land first, on the day they were made on (with their undo step)
        // — the reload after the switch would cancel them (§9.2 of the undo plan).
        await _pendingSaves.WaitAsync();
        await _busy.RunAsync(() => _session.SetCurrentDayAsync(day));
    }

    [RelayCommand]
    private async Task AddGroupAsync()
    {
        if (_session.CurrentDay is null || !await EnsureDayEditableAsync())
            return;

        // Add a blank, named-later row (the user types the name in-grid; the debounced save then
        // persists the rename). Mirrors the control-points "add blank row" flow.
        var row = await RunUndoAsync(CaptureUndoAction(Localization.Get("Groups.Add")),
            () => _busy.RunAsync(() => _editor.AddGroupToDayAsync(string.Empty)));
        var added = CreateRow(row);
        Groups.Add(added);
        RaiseColumnVisibility();
        ShowAddedRow(added);
    }

    /// <summary>
    /// «Змінити порядок груп»: drag the day's groups into a new order (the start-order editor's drag). The order is
    /// the day's <c>GroupDaySettings.Order</c> — what this grid, the protocols, the draw and the online results follow.
    /// One undo step; other pages and stations reload through the change bus.
    /// </summary>
    [RelayCommand]
    private async Task ReorderGroupsAsync()
    {
        if (_session.CurrentDay is null || Groups.Count < 2 || !await EnsureDayEditableAsync())
            return;

        // Saves still debouncing would be lost on the reload after the reorder.
        await _pendingSaves.WaitAsync();
        var items = Groups.Select(g => new GroupOrderItem(g.GroupId, g.Name,
            string.IsNullOrWhiteSpace(g.DistanceText)
                ? string.Empty
                : string.Format(CultureInfo.CurrentCulture, Localization.Get("Groups.Order.Distance"), g.DistanceText.Trim())));
        var order = await _dialogs.ShowGroupOrderAsync(new GroupOrderViewModel(Localization, items));
        if (order is null)
            return;

        await RunUndoAsync(CaptureUndoAction(Localization.Get("Groups.Order")),
            () => _busy.RunAsync(() => _editor.ReorderDayGroupsAsync(order)));
        await LoadAsync();
    }

    [RelayCommand]
    private async Task PullAllGroupsAsync()
    {
        if (_session.CurrentDay is null || !await EnsureDayEditableAsync())
            return;

        await RunUndoAsync(CaptureUndoAction(Localization.Get("Groups.PullAll")), () => _busy.RunAsync(() => _editor.PullAllGroupsIntoDayAsync()));
        // Reload so the merged set renders in the correct order.
        await LoadAsync();
    }

    [RelayCommand]
    private async Task RecalculateAgeWindowsAsync()
    {
        if (_session.CurrentEvent is null || !await EnsureDayEditableAsync())
            return;

        // Recompute every group's birth-year window from its name (overwriting any hand-edited bounds),
        // then reload so the grid's Min/Max birth-year cells show the new values.
        await RunUndoAsync(CaptureUndoAction(Localization.Get("Groups.RecalcAge")), () => _busy.RunAsync(() => _editor.RecalculateGroupAgeWindowsAsync()));
        await LoadAsync();
    }

    /// <summary>
    /// Runs the single "Import from XML" action (chosen by the view's file picker): the shared flow
    /// parses the file, shows the two-toggle modal, and imports both control points and groups for
    /// the current day. This page then reloads its groups.
    /// </summary>
    public async Task ImportFromXmlAsync(string xml, string? fileName = null, byte[]? content = null)
    {
        // An IOF ClassList brings only groups: add / fill them on this day (preview first, one undo step).
        if (BusinessLogic.Services.IofListReader.RootName(xml) == "ClassList")
        {
            if (await IofListImport.ClassesAsync(xml, Localization, _editor, _dialogs, _busy,
                    write => RunUndoAsync(CaptureUndoAction(Localization.Get("IofLists.Classes.Title")), write)))
                await LoadAsync();
            return;
        }
        if (await _importFlow.RunAsync(xml, fileName, content))
            await LoadAsync();
    }

    /// <summary>
    /// «Експорт дистанцій (IOF XML)»: the day's control points, courses and course assignments as an IOF 3.0
    /// <c>CourseData</c>; null without a day. The view runs the save dialog.
    /// </summary>
    public async Task<IofExportResult?> ExportCourseDataAsync()
    {
        if (_session.CurrentEvent is not { } competition || _session.CurrentDay is not { } day)
            return null;
        var bytes = await _busy.RunAsync(() => _iof.BuildCourseDataAsync(day.Id, Localization.Get("Header.Day")));
        var days = await _busy.RunAsync(() => _editor.GetDaysAsync());
        var fileName = ExportFileName.Build(
            Localization, "Groups.ExportCourses.NamePart", competition.Name, "xml", day, multiDay: days.Count > 1);
        return new IofExportResult(bytes, fileName);
    }

    /// <summary>Writes the file the user picked (handles a locked target). Used by the view.</summary>
    public IExportFileSaver FileSaver { get; }

    /// <summary>The «збережено» toast. Used by the view.</summary>
    public IToastService Toasts { get; }

    // The grid's delete button binds to this command. A plain click asks for confirmation first;
    // Ctrl+Click passes skipConfirm via DeleteGroupNoConfirm below. The Delete key on a selected row
    // is routed through DeleteSelectedGroupAsync in the view.
    [RelayCommand]
    private Task DeleteGroupAsync(GroupDayRowViewModel? row) => RemoveGroupAsync(row, skipConfirm: false);

    public Task DeleteGroupNoConfirmAsync(GroupDayRowViewModel? row) => RemoveGroupAsync(row, skipConfirm: true);

    /// <summary>Deletes the currently selected group (Delete key); confirms unless skipConfirm.</summary>
    public Task DeleteSelectedGroupAsync(bool skipConfirm) => RemoveGroupAsync(SelectedGroup, skipConfirm);

    private async Task RemoveGroupAsync(GroupDayRowViewModel? row, bool skipConfirm)
    {
        if (row is null)
            return;

        var confirmed = false;
        if (!skipConfirm)
        {
            confirmed = await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
                Localization,
                titleKey: "Groups.Delete.ConfirmTitle",
                messageKey: "Groups.Delete.ConfirmMessage"));
            if (!confirmed)
                return;
        }

        if (_saveTimers.TryGetValue(row.Id, out var cts))
        {
            cts.Cancel();
            _saveTimers.Remove(row.Id);
        }

        // Remove from the grid immediately and run the SQLite delete in the background — the user
        // never waits on the DB for a delete. If the removed row was the focused one, move the
        // selection onto its neighbour so the grid keeps a sensible focus instead of clearing it.
        row.PropertyChanged -= OnRowPropertyChanged;
        if (ReferenceEquals(SelectedGroup, row))
            SelectedGroup = GridSelection.NeighbourAfterRemoval(Groups, row);
        Groups.Remove(row);
        RaiseColumnVisibility();

        // One undo step (after the answer, so a cancelled delete leaves none): undoing it puts the group back on the day
        // with its course, settings, teams and leg courses; the reload after the undo shows the row again.
        var step = CaptureUndoAction(string.Format(Localization.Get("Undo.Label.DeleteRow"),
            string.IsNullOrWhiteSpace(row.Name) ? "—" : row.Name.Trim()));
        var (id, groupId) = (row.Id, row.GroupId);
        _ = RunUndoAsync(step, () => _editor.RemoveGroupFromDayAsync(id, groupId));

        // The confirmation modal stole keyboard focus to the overlay; pull it back to the grid
        // (now on the new selected row) so focus doesn't end up on the top menu.
        if (confirmed)
            RequestGridFocus();
    }

    // ── Competition-level settings strip: change handlers + debounced save

    partial void OnDefaultCourseSetterChanged(string value)
    {
        // Live-propagate the new global course-setter to every row's placeholder so empty cells update
        // immediately (no reload needed). The trimmed value is what a blank cell inherits.
        var placeholder = (value ?? string.Empty).Trim();
        foreach (var row in Groups)
            row.CourseSetterPlaceholder = placeholder;
        QueueInfoSave();
    }

    partial void OnDefaultCourseSetterCategoryChanged(string value)
    {
        var placeholder = (value ?? string.Empty).Trim();
        foreach (var row in Groups)
            row.CourseSetterCategoryPlaceholder = placeholder;
        QueueInfoSave();
    }

    partial void OnSelectedDefaultPointsRuleChanged(PointsRuleOption? value)
    {
        // The competition default rule changed — refresh the per-group "(default: …)" sentinel label so
        // every group combo that inherits the default shows the new name immediately.
        var name = RuleName(value?.Id);
        foreach (var option in _rowPointsRuleOptions)
            if (option.Id is null)
                option.UpdateDefaultName(name);
        QueueInfoSave();
    }

    private void QueueInfoSave()
    {
        if (_suppressInfoSave || _info is null)
            return;

        _infoSaveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _infoSaveCts = cts;
        _pendingSaves.Track(SaveInfoDebouncedAsync(cts.Token));
    }

    private async Task SaveInfoDebouncedAsync(CancellationToken token)
    {
        try
        {
            await Task.Delay(SaveDebounce, token);

            // Snapshot the edited fields onto the loaded info (UI thread) before the SQLite write.
            var info = _info;
            if (info is null)
                return;
            info.CourseSetter = (DefaultCourseSetter ?? string.Empty).Trim();
            info.CourseSetterCategory = (DefaultCourseSetterCategory ?? string.Empty).Trim();
            info.DefaultPointsRuleId = SelectedDefaultPointsRule?.Id;

            await Task.Run(() => _editor.SaveInfoAsync(info, token), token);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    // Invoked by a row on every edit (UI thread). Resets that row's debounce timer. The undo step is taken here, at the
    // change (an open edit session or paste joins it); the debounced write — the last one wins — runs under the latest
    // step, so two edits of a row within the pause are one step (У-16).
    private void RequestRowSave(GroupDayRowViewModel row, string columnKey)
    {
        if (row.IsApplying)
            return;

        var step = CaptureUndo(UndoLabel(columnKey, row.Name));
        if (_saveTimers.TryGetValue(row.Id, out var existing))
            existing.Cancel();

        var cts = new CancellationTokenSource();
        _saveTimers[row.Id] = cts;
        _pendingSaves.Track(SaveRowDebouncedAsync(row, step, cts.Token)); // fire-and-forget; the UI is never blocked
    }

    private async Task SaveRowDebouncedAsync(GroupDayRowViewModel row, UndoEntry? step, CancellationToken token)
    {
        try
        {
            await Task.Delay(SaveDebounce, token);
            // ToRow() reads VM state, so snapshot it here (UI thread) before offloading the
            // synchronous SQLite write to the pool. Autosave bypasses the busy overlay on purpose.
            var dto = row.ToRow();

            // A name another group already has merges the two for good (participants, courses, settings): ask
            // first; a «no» puts the old name back.
            if (await Task.Run(() => _editor.FindGroupNameClashAsync(dto.GroupId, dto.Name ?? string.Empty, token), token) is { } clash)
            {
                var merge = await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
                    Localization, titleKey: "Groups.Merge.Title", messageKey: "Groups.Merge.Message", confirmKey: "Groups.Merge.Confirm")
                {
                    MessageArgs = [clash.CurrentName, clash.ExistingName]
                });
                if (!merge)
                {
                    await LoadAsync();
                    return;
                }
            }

            // A merge is part of the same step (its question answered): undoing it splits the groups again.
            var merged = await RunUndoAsync(step, () => _editor.UpdateGroupDayRowAsync(dto, token));

            // Renamed onto an existing group ⇒ this row was folded into it; reload to show the merged group.
            if (merged)
                await LoadAsync();
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private void CancelAllTimers()
    {
        foreach (var cts in _saveTimers.Values)
            cts.Cancel();
        _saveTimers.Clear();
        _scatterSaveCts?.Cancel();
        CancelLegCountTimers();
    }
}

/// <summary>
/// One editable row in the bottom courses table (scatter variants / relay leg courses): a display <see cref="Code"/>
/// (e.g. "A"), the course's <see cref="CourseOrder"/> string and — read only in «своя на кожен етап» — the
/// <see cref="Leg"/> it is run on. Raises <see cref="Changed"/> on any edit so the page can debounce-save the whole set.
/// </summary>
public sealed partial class CourseVariantRowViewModel : ObservableObject
{
    private readonly Func<string, string> _describe;

    public CourseVariantRowViewModel(string code, string courseOrder, int? leg, Func<string, string> describe)
    {
        _code = code;
        _courseOrder = courseOrder;
        _legText = FormatLeg(leg);
        _describe = describe;
    }

    /// <summary>The order / pattern check (Р-40): «✓», or the first structural error.</summary>
    public string Check => _describe(CourseOrder);

    /// <summary>True when the course has a structural error (red check cell).</summary>
    public bool HasError => Check.StartsWith('✕');

    /// <summary>Raised whenever the code, course order or leg is edited.</summary>
    public event Action? Changed;

    [ObservableProperty]
    private string _code;

    [ObservableProperty]
    private string _courseOrder;

    /// <summary>The «Етап» cell as typed.</summary>
    [ObservableProperty]
    private string _legText;

    /// <summary>The leg the course is run on («своя на кожен етап»); null when blank or not a positive number.</summary>
    public int? Leg =>
        int.TryParse(LegText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var leg) && leg >= 1 ? leg : null;

    /// <summary>Why the «Етап» cell is red (no leg typed for a course, or no such leg); blank when fine. Set by the page.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasLegProblem))]
    private string _legProblem = string.Empty;

    public bool HasLegProblem => LegProblem.Length > 0;

    /// <summary>Copies fresh values onto the row (only a changed cell raises); the page suppresses the save meanwhile.</summary>
    public void Apply(string code, string courseOrder, int? leg)
    {
        Code = code;
        CourseOrder = courseOrder;
        if (Leg != leg)
            LegText = FormatLeg(leg);
    }

    private static string FormatLeg(int? leg) => leg?.ToString(CultureInfo.InvariantCulture) ?? string.Empty;

    partial void OnCodeChanged(string value) => Changed?.Invoke();

    partial void OnLegTextChanged(string value)
    {
        OnPropertyChanged(nameof(Leg));
        Changed?.Invoke();
    }
    partial void OnCourseOrderChanged(string value)
    {
        OnPropertyChanged(nameof(Check));
        OnPropertyChanged(nameof(HasError));
        Changed?.Invoke();
    }
}
