using System.Collections.ObjectModel;
using System.Globalization;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.ViewModels.Shared;
using OrientPyx.BusinessLogic.Services.Undo;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// «Онлайн-результати» — publishes the CURRENT competition day's computed results to the online
/// (Supabase) service every N seconds as a background process, surfaced in the top-bar block like the
/// chip / finish auto-read. App-level connection keys come from Settings; this page edits the
/// per-competition publish options (slug / title / subtitle / standings / points) and starts/stops the
/// publish loop. The data published is OrientPyx's own computed results (the same the protocols show) —
/// the published day is the active session day.
/// </summary>
public sealed partial class OnlineResultsViewModel : PageViewModelBase
{
    private const int MaxLogLines = 200;

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IAppSettingsService _appSettings;
    private readonly IResultPublisher _publisher;
    private readonly IBackgroundActivityService _activities;
    private readonly IBusyService _busy;
    private readonly IActivityLog _log;
    private readonly IDialogService _dialogs;

    // Serialises publisher calls: a publish tick and a full reload must not interleave (a tick's upsert landing
    // mid-wipe, or both touching the publisher's metadata memory at once).
    private readonly SemaphoreSlim _publishGate = new(1, 1);

    // The running publish loop; null when stopped.
    private CancellationTokenSource? _publishCts;
    private Task? _publishTask;

    // Top-bar activity handle while publishing; null when off.
    private OnlineResultsActivity? _activity;

    // The app-level connection settings, loaded on Load and refreshed when publishing starts.
    private OnlineApiSettings _api = OnlineApiSettings.Empty;

    public OnlineResultsViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IAppSettingsService appSettings,
        IResultPublisher publisher,
        IBackgroundActivityService activities,
        IBusyService busy,
        IActivityLog log,
        IDialogService dialogs,
        IDataChangeBus bus,
        IWorkspaceMode mode,
        IDisciplineStrategyProvider strategies)
        : base(localization)
    {
        _strategies = strategies;
        _editor = editor;
        _session = session;
        _appSettings = appSettings;
        _publisher = publisher;
        _activities = activities;
        _busy = busy;
        _log = log;
        _dialogs = dialogs;
        // Live data: everything the results depend on — see ReloadAsync.
        ObserveData(bus, session, mode,
            DataArea.Participants, DataArea.ParticipantDays, DataArea.Readouts, DataArea.Groups, DataArea.GroupDaySettings,
            DataArea.ControlPoints, DataArea.CourseVariants, DataArea.Relay, DataArea.Days, DataArea.Settings,
            DataArea.CustomFields, DataArea.Competition, DataArea.AppData);

        Columns = new OnlineColumnsEditorViewModel(localization);
        Columns.Changed += (_, _) =>
        {
            UpdatePointsColumnVisible();
            RequestPreviewRefresh();
            ScheduleAutoSave();
        };

        // Singleton VM: reload on a session change. Publishing belongs to the competition and day it was started on
        // (_runDay): another competition stops it; another day on the pages, closing the day, saving «Інформація» or
        // a station's edit do not. SessionChanged may be raised on a pool thread, so marshal onto the UI thread.
        // The team standings are added up over several days — recomputed on the next tick only after the publication's
        // competition changed (any area, any day: a read-out on another day moves a standing too), not on every tick.
        bus.Changed += (_, change) =>
        {
            if (string.Equals(change.EventFolderPath, _runEvent, StringComparison.Ordinal))
                _standingsDirty = true;
        };

        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsPublishing && !string.Equals(_runEvent, _session.CurrentEvent?.FolderPath, StringComparison.Ordinal))
                StopPublishing();
            _previewSource = null; // the day's cached snapshot no longer applies
            _previewSourceDay = Guid.Empty;
            LoadAsync().Forget();
        });
    }

    public override string NavKey => "Nav.OnlineResults";
    public override string TitleKey => "Page.OnlineResults.Title";
    public override string TextKey => "Page.OnlineResults.Text";

    /// <summary>Raised when the user clicks "go to settings" on the top-bar activity — asks the shell to show this page.</summary>
    public event EventHandler? NavigateToSelfRequested;

    // --- Per-competition publish options (editable)

    [ObservableProperty]
    private string _slug = string.Empty;

    [ObservableProperty]
    private string _title = string.Empty;

    [ObservableProperty]
    private string _subtitle = string.Empty;

    [ObservableProperty]
    private bool _standings;

    /// <summary>The competition's team standings (with a name), each with its «Публікувати онлайн» — the tick of
    /// «Загальнокомандний залік», shown here too.</summary>
    public ObservableCollection<OnlineTeamStandingOption> TeamStandings { get; } = [];

    [ObservableProperty]
    private bool _hasTeamStandings;

    /// <summary>The «Сума» tie-break choices: «Типово» (the site's own rule), every day, «Без пріоритету».</summary>
    public ObservableCollection<DayOption> PriorityDayOptions { get; } = [];

    /// <summary>The chosen «Сума» tie-break — a day as in «Протокол по сумі днів», «Без пріоритету», or «Типово».</summary>
    [ObservableProperty]
    private DayOption? _priorityDay;

    /// <summary>The choice only means something with the «Сума» tab on and more than one day.</summary>
    public bool ShowPriorityDay => Standings && DayOptions.Count > 1;

    // The two choices that are not a day; picked by reference (their Day is null).
    private DayOption? _priorityDefault;
    private DayOption? _priorityNone;
    private string _priorityDaysKey = string.Empty;

    /// <summary>True when the «Очки» column is enabled (large or small screen) in the column editor. Gates the
    /// points-rule status/warning below — there's no longer a separate "show points" toggle: the column's own
    /// visibility check-boxes decide whether it appears.</summary>
    [ObservableProperty]
    private bool _pointsColumnVisible;

    /// <summary>The editor for which result columns the spectator frontend displays, each with its large /
    /// small-screen visibility (sent as display_config).</summary>
    public OnlineColumnsEditorViewModel Columns { get; }

    /// <summary>A live mock-up of the spectator results table for the active day — reflects the column order +
    /// large-screen set + a per-column phone-hidden badge; its header cells are the drag-reorder surface.</summary>
    public OnlinePreviewViewModel Preview { get; } = new();

    // --- «Очки» rule status (shown next to the "show points column" checkbox)

    /// <summary>True when at least one points rule applies to the active day (a competition default or a
    /// per-group override). When false, the published «Очки» column will be empty — surfaced as a warning.</summary>
    [ObservableProperty]
    private bool _hasPointsRule;
    private readonly IDisciplineStrategyProvider _strategies;

    /// <summary>The warning shown when NO rule applies — «жодній групі не призначено правило…».</summary>
    [ObservableProperty]
    private string _pointsWarning = string.Empty;

    /// <summary>When a rule DOES apply: a line naming the effective default rule and its formula/table.</summary>
    [ObservableProperty]
    private string _pointsFormulaInfo = string.Empty;

    /// <summary>When some groups deviate from the default (own rule or explicit "no points"): a line listing
    /// those exception groups. Empty when every group uses the default.</summary>
    [ObservableProperty]
    private string _pointsExceptionsInfo = string.Empty;

    // --- Connection state (read-only here; edited in Settings)

    /// <summary>True when the app-level Supabase URL + service-role key are configured.</summary>
    [ObservableProperty]
    private bool _isConnectionConfigured;

    /// <summary>The configured Supabase URL, shown read-only as a hint (blank → "налаштуйте в Settings").</summary>
    [ObservableProperty]
    private string _supabaseUrl = string.Empty;

    // --- Publish loop state

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStopped))]
    private bool _isPublishing;

    [ObservableProperty]
    private bool _isPaused;

    public bool IsStopped => !IsPublishing;

    /// <summary>True while «Перезавантажити результати за всі дні» is wiping and re-uploading.</summary>
    [ObservableProperty]
    private bool _isReloading;

    /// <summary>Selectable days for the top-right day picker — the published day is the selected one.</summary>
    public ObservableCollection<DayOption> DayOptions { get; } = [];

    [ObservableProperty]
    private DayOption? _selectedDay;

    /// <summary>Day picker is shown only when the competition has more than one day.</summary>
    public bool ShowDaySelector => DayOptions.Count > 1;

    // True while LoadAsync syncs SelectedDay to the session, so the setter does NOT call
    // SetCurrentDayAsync (which would re-raise SessionChanged → LoadAsync in a loop).
    private bool _syncingDay;

    /// <summary>The spectator links generated for the configured competition (one per day, + «Сума»).</summary>
    public ObservableCollection<string> Links { get; } = [];

    /// <summary>The publish log, newest at the bottom.</summary>
    public ObservableCollection<string> LogLines { get; } = [];

    /// <summary>The whole log as one block of text, so the View can show it in a single selectable/copyable
    /// control (drag-select across lines). Refreshed whenever <see cref="LogLines"/> changes.</summary>
    public string LogText => string.Join(Environment.NewLine, LogLines);

    /// <inheritdoc />
    /// <remarks>
    /// Drops the cached day snapshot and re-renders the preview; the publish options on screen are left alone
    /// (they auto-save, and a reload mid-edit would overwrite the pending value). The publisher, when running,
    /// builds a fresh snapshot on its own tick.
    /// </remarks>
    protected override Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        _previewSource = null;
        _previewSourceDay = Guid.Empty;
        RequestPreviewRefresh(immediate: true);
        return Task.CompletedTask;
    }

    /// <summary>Reloads the connection state, the per-competition options and the spectator links.</summary>
    public async Task LoadAsync()
    {
        if (_session.CurrentEvent is null)
            return;

        // Opening the page reads the day afresh: a change made on another page of this app (a group's discipline,
        // a result) is this machine's own write, which the change bus does not replay here (see ObserveData).
        _previewSource = null;
        _previewSourceDay = Guid.Empty;

        var (api, publish, rules, info, groups, days, teamStandings) = await _busy.RunAsync(async () =>
        {
            var a = await _appSettings.GetOnlineApiSettingsAsync();
            var p = await _editor.GetOnlinePublishSettingsAsync();
            // The same rules the results use: the catalogue plus the competition's own copies.
            var r = (await _editor.GetPointsRuleChoicesAsync()).Select(c => c.Rule).ToList();
            var i = await _editor.GetInfoAsync();
            // The published day is the active session day; describe its groups (null when no day).
            var g = _session.CurrentDay is null
                ? (IReadOnlyList<GroupDayRow>)[]
                : await _editor.GetGroupDayRowsAsync();
            var d = await _editor.GetDaysAsync();
            var t = await _editor.GetTeamStandingsSettingsAsync();
            return (a, p, r, i, g, d, t);
        });

        // Day picker — same pattern as the other per-day pages: switching the day re-points the session.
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
        OnPropertyChanged(nameof(ShowPriorityDay));

        _api = api;
        SupabaseUrl = api.SupabaseUrl;
        IsConnectionConfigured = api.IsReadyToPublish;

        _loading = true; // filling the fields must not trigger auto-save
        try
        {
            if (publish is not null)
            {
                Slug = publish.Slug;
                Title = publish.Title;
                Subtitle = publish.Subtitle;
                Standings = publish.Standings;
                Columns.Load(publish.EffectiveDisplay);
            }
            RebuildPriorityDays(days, publish);
        }
        finally
        {
            _loading = false;
        }

        UpdatePointsColumnVisible();
        UpdatePointsRuleStatus(rules, info?.DefaultPointsRuleId, groups);
        LoadTeamStandings(teamStandings);
        RebuildLinks();
        RequestPreviewRefresh(immediate: true);
    }

    // The standings' «Публікувати онлайн», read with the page (the standings page reads the setting afresh when shown).
    // A standing without a name is never published, so it is not listed.
    private void LoadTeamStandings(TeamStandingsSettings settings)
    {
        TeamStandings.Clear();
        foreach (var standing in settings.Standings.Where(s => s.Name.Trim().Length > 0))
            TeamStandings.Add(new OnlineTeamStandingOption(standing.Id, standing.Name.Trim(), standing.PublishOnline,
                SetStandingPublishedAsync));
        HasTeamStandings = TeamStandings.Count > 0;
    }

    // A tick here: the standing's own setting, read afresh and written back; the next tick publishes the new set.
    private async Task SetStandingPublishedAsync(Guid standingId, bool publish)
    {
        RebuildLinks();
        var settings = await _editor.GetTeamStandingsSettingsAsync();
        var standing = settings.Standings.FirstOrDefault(s => s.Id == standingId);
        if (standing is null || standing.PublishOnline == publish)
            return;
        standing.PublishOnline = publish;
        await _editor.SaveTeamStandingsSettingsAsync(settings);
        _standingsDirty = true;
    }

    // True when the current options already represent exactly these days (same count and numbers, in order).
    private bool SameDays(IReadOnlyList<EventDay> days)
    {
        if (DayOptions.Count != days.Count)
            return false;
        for (var i = 0; i < days.Count; i++)
            if (DayOptions[i].Number != days[i].Number)
                return false;
        return true;
    }

    // Driven by the day ComboBox. Switching the session's day re-raises SessionChanged, which reloads this
    // page (and stops publishing); the _syncingDay guard stops LoadAsync's reassignment from re-entering.
    partial void OnSelectedDayChanged(DayOption? value)
    {
        if (_syncingDay || value?.Day is null)
            return;
        if (_session.CurrentDay?.Number == value.Number)
            return;

        _busy.RunAsync(() => _session.SetCurrentDayAsync(value.Day)).Forget();
    }

    // Recomputes whether the «Очки» column is enabled on either screen, so the points-rule status below the
    // options is shown only when the column will actually appear.
    private void UpdatePointsColumnVisible() =>
        PointsColumnVisible = Columns.Columns.Any(c => c.Key == "points" && (c.Lg || c.Sm));

    // Describes the «Очки» situation for the active day, for the info/warning beside the "show points
    // column" checkbox. The effective rule per group is its own PointsRuleId override, else the competition
    // default; Guid.Empty means an explicit "no points". When NOTHING applies we warn the column will be
    // empty; otherwise we name the default rule + its formula/table and list any deviating (exception) groups.
    private void UpdatePointsRuleStatus(
        IReadOnlyList<PointsRule> rules, Guid? defaultRuleId, IReadOnlyList<GroupDayRow> groups)
    {
        PointsWarning = string.Empty;
        PointsFormulaInfo = string.Empty;
        PointsExceptionsInfo = string.Empty;

        var byId = rules.ToDictionary(r => r.Id);
        PointsRule? Effective(Guid? id) =>
            id is { } gid && gid != Guid.Empty && byId.TryGetValue(gid, out var rule) ? rule : null;

        var defaultRule = Effective(defaultRuleId);

        // A group earns points when its effective rule (override, else default) resolves to a real rule, or when
        // its discipline awards «Очки» itself (a plugin, API 6) — then the rule does not matter.
        bool OwnPoints(GroupDayRow g) => _strategies.For(g.DisciplineOverride ?? g.DayDefaultDiscipline).AwardsOwnPoints;
        bool GroupScores(GroupDayRow g) =>
            OwnPoints(g) || (g.PointsRuleId is { } over
                ? over != Guid.Empty && byId.ContainsKey(over)
                : defaultRule is not null);

        HasPointsRule = defaultRule is not null || groups.Any(GroupScores);

        if (!HasPointsRule)
        {
            PointsWarning = Localization.Get("OnlineResults.Points.Warning");
            return;
        }

        // The headline formula/table line. When there's a default, it names that; when only some groups
        // have a rule (no default), it says points come from per-group rules instead.
        PointsFormulaInfo = defaultRule is not null
            ? string.Format(Localization.Get("OnlineResults.Points.Formula"),
                defaultRule.Name, DescribeRule(defaultRule))
            : groups.All(g => OwnPoints(g) || !GroupScores(g))
                ? Localization.Get("OnlineResults.Points.FromDiscipline")
                : Localization.Get("OnlineResults.Points.PerGroupOnly");

        // Exception groups: those whose effective rule differs from the default (an explicit other rule,
        // or an explicit "no points"). Only meaningful when a default exists.
        if (defaultRule is not null)
        {
            var exceptions = new List<string>();
            foreach (var g in groups)
            {
                if (OwnPoints(g))
                {
                    exceptions.Add($"{g.Name} — {Localization.Get("OnlineResults.Points.FromDisciplineShort")}");
                    continue;
                }
                if (g.PointsRuleId is not { } over)
                    continue; // inherits the default — not an exception
                var label = over == Guid.Empty
                    ? Localization.Get("OnlineResults.Points.NoPoints")
                    : byId.TryGetValue(over, out var rule) ? rule.Name : Localization.Get("OnlineResults.Points.NoPoints");
                exceptions.Add($"{g.Name} — {label}");
            }

            if (exceptions.Count > 0)
                PointsExceptionsInfo = string.Format(
                    Localization.Get("OnlineResults.Points.Exceptions"),
                    string.Join("; ", exceptions));
        }
    }

    // A short human description of how a rule scores: the formula text, or "таблиця місць" for a table.
    private string DescribeRule(PointsRule rule) =>
        rule.Kind == PointsRuleKind.Formula && !string.IsNullOrWhiteSpace(rule.Formula)
            ? rule.Formula!
            : Localization.Get("OnlineResults.Points.TableKind");

    // Builds the shareable spectator links in the frontend's hash form: {base}/#/{slug}/d{n} per day,
    // plus a «Сума» link when standings are on and a «Командний залік» one ({slug}/team — the site's tabs switch between
    // several standings) when any team standing is published. Empty when the base URL or slug isn't set.
    private void RebuildLinks()
    {
        Links.Clear();
        var baseUrl = _api.PublicBaseUrl.TrimEnd('/');
        if (string.IsNullOrWhiteSpace(baseUrl) || string.IsNullOrWhiteSpace(Slug))
            return;

        var dayCount = Math.Max(1, _session.CurrentEvent?.DayCount ?? 1);
        for (var d = 1; d <= dayCount; d++)
            Links.Add($"{baseUrl}/#/{Slug}/d{d}");
        if (Standings)
            Links.Add($"{baseUrl}/#/{Slug}/sum");
        if (TeamStandings.Any(s => s.Publish))
            Links.Add($"{baseUrl}/#/{Slug}/team");
    }

    partial void OnSlugChanged(string value)
    {
        RebuildLinks();
        ScheduleAutoSave();
    }

    partial void OnStandingsChanged(bool value)
    {
        RebuildLinks();
        OnPropertyChanged(nameof(ShowPriorityDay));
        ScheduleAutoSave();
    }

    partial void OnPriorityDayChanged(DayOption? value) => ScheduleAutoSave();

    // The «Сума» tie-break dropdown: «Типово» first — a competition never configured keeps the order the site always
    // showed — then the days, then «Без пріоритету», as «Протокол по сумі днів» offers them. The list is rebuilt only
    // when the days change (a ComboBox keeps its selection by reference); the selection follows the saved settings.
    private void RebuildPriorityDays(IReadOnlyList<EventDay> days, OnlinePublishSettings? publish)
    {
        _priorityDefault ??= DayOption.Roster(Localization, "OnlineResults.PriorityDay.Default");
        _priorityNone ??= DayOption.Roster(Localization, "OnlineResults.PriorityDay.None");
        var key = string.Join(",", days.Select(d => $"{d.Id}:{d.Number}"));
        if (key != _priorityDaysKey || PriorityDayOptions.Count == 0)
        {
            _priorityDaysKey = key;
            PriorityDayOptions.Clear();
            PriorityDayOptions.Add(_priorityDefault);
            foreach (var day in days)
                PriorityDayOptions.Add(new DayOption(day, Localization));
            PriorityDayOptions.Add(_priorityNone);
        }
        else
        {
            DayOption.SyncAll(PriorityDayOptions.Where(o => o.Day is not null).ToList(), days);
        }

        PriorityDay = publish is { NoPriorityDay: true }
            ? _priorityNone
            : PriorityDayOptions.FirstOrDefault(o => o.Day is not null && o.Day.Id == publish?.PriorityDayId) ?? _priorityDefault;
    }

    // The preview mirrors the published header; keep it in step as the user edits the title/subtitle.
    partial void OnTitleChanged(string value)
    {
        Preview.Title = value;
        ScheduleAutoSave();
    }

    partial void OnSubtitleChanged(string value)
    {
        Preview.Subtitle = value;
        ScheduleAutoSave();
    }

    // --- Auto-save
    // The publish options persist automatically whenever the user edits them — there's no Save button. A burst
    // of edits (typing, dragging) is debounced into ONE write, and the write itself runs on a pool thread (no
    // busy overlay), so the UI never blocks. LoadAsync sets a guard so filling the fields doesn't self-save.

    private const int AutoSaveDebounceMs = 600;
    private CancellationTokenSource? _autoSaveCts;
    private bool _loading;

    private void ScheduleAutoSave()
    {
        if (_loading || _session.CurrentEvent is null)
            return;

        _autoSaveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _autoSaveCts = cts;
        _ = AutoSaveAsync(cts.Token);
    }

    private async Task AutoSaveAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(AutoSaveDebounceMs, ct); // collapse a burst of edits into one write
            await PersistAsync(ct);
            RebuildLinks();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppendLog(string.Format(Localization.Get("OnlineResults.Log.Error"), Flatten(ex)));
        }
    }

    // Persists the current options (with the given enabled flag) off the UI thread and resets the publisher's
    // metadata cache so the next tick re-uploads events/days/groups.
    private async Task PersistAsync(CancellationToken ct = default, bool? enabled = null)
    {
        if (_session.CurrentEvent is null)
            return;

        var settings = BuildSettings(enabled ?? IsPublishing);
        await Task.Run(() => _editor.SaveOnlinePublishSettingsAsync(settings, ct), ct);
        _publisher.ResetMetadata();
    }

    // --- Start / stop publishing

    [RelayCommand]
    private async Task StartPublishingAsync()
    {
        if (IsPublishing || _session.CurrentEvent is null)
            return;

        // Re-read the connection settings (the user may have just filled them in on Settings).
        _api = await _appSettings.GetOnlineApiSettingsAsync();
        IsConnectionConfigured = _api.IsReadyToPublish;
        SupabaseUrl = _api.SupabaseUrl;
        if (!_api.IsReadyToPublish)
        {
            AppendLog(Localization.Get("OnlineResults.Log.NotConfigured"));
            return;
        }

        if (_session.CurrentDay is null)
        {
            AppendLog(Localization.Get("OnlineResults.Log.NoDay"));
            return;
        }

        IsPublishing = true;
        IsPaused = false;
        _runDay = _session.CurrentDay;
        _runEvent = _session.CurrentEvent?.FolderPath;
        _lastDuplicates = string.Empty;
        _lastUnnumbered = -1; // a fresh run notes the un-numbered participants again
        _consecutiveFailures = 0;
        _lastFailureKey = null;
        _firstTickLogged = false;
        _standingsDirty = true;
        _standingsCache = null;
        _lastStandingsNote = null;

        // Persist the current options + that publishing is enabled, and reset the publisher's metadata cache.
        // Drop any pending debounced auto-save so it can't overwrite Enabled with the pre-start value.
        _autoSaveCts?.Cancel();
        await PersistAsync(enabled: true);

        ShowActivity();

        _publishCts = new CancellationTokenSource();
        _publishTask = Task.Run(() => PublishLoopAsync(_publishCts.Token));
        _log.Action("Online results: publishing started");
    }

    [RelayCommand]
    private void StopPublishing()
    {
        if (!IsPublishing)
            return;

        _autoSaveCts?.Cancel(); // drop any pending auto-save; we write Enabled:false explicitly below
        _publishCts?.Cancel();
        _publishCts = null;
        _publishTask = null;
        IsPublishing = false;
        IsPaused = false;
        HideActivity();
        AppendLog(Localization.Get("OnlineResults.Log.Stopped"));
        _log.Action("Online results: publishing stopped");

        // Record that publishing is no longer enabled for this competition.
        _editor.SaveOnlinePublishSettingsAsync(BuildSettings(enabled: false)).Forget();
    }

    // The options on screen as settings. Points is always enabled: whether the «Очки» column appears is decided purely
    // by its own large/small-screen visibility in the column config (display_config), not a separate toggle.
    private OnlinePublishSettings BuildSettings(bool enabled) => new(
        Slug.Trim(), Title.Trim(), Subtitle.Trim(), Standings, Points: true, Enabled: enabled,
        Columns: null, Display: Columns.BuildConfig(),
        PriorityDayId: PriorityDay?.Day?.Id,
        NoPriorityDay: PriorityDay is not null && ReferenceEquals(PriorityDay, _priorityNone));

    // The publish loop — runs on a pool thread. Each tick builds a snapshot for the active day and pushes it.
    // Building the snapshot is SQLite work (off the UI thread already); only log/UI writes hop back.
    private async Task PublishLoopAsync(CancellationToken ct)
    {
        // A background process never joins the undo step of the action that started it.
        using var noUndo = UndoScope.Suppress();
        var interval = TimeSpan.FromSeconds(Math.Max(OnlineApiSettings.MinIntervalSeconds, _api.IntervalSeconds));

        while (!ct.IsCancellationRequested)
        {
            if (!IsPaused)
            {
                try
                {
                    await PublishOnceAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    ReportFailure(ex);
                }
            }

            try
            {
                await Task.Delay(interval, ct);
            }
            catch (TaskCanceledException)
            {
                break;
            }
        }
    }

    // The day and competition a running publication is for (set on start).
    private BusinessLogic.Entities.EventDay? _runDay;
    private string? _runEvent;

    private async Task PublishOnceAsync(CancellationToken ct)
    {
        var day = _runDay;
        if (day is null)
            return;

        var publish = await _editor.GetOnlinePublishSettingsAsync(ct);
        if (publish is null)
            return;

        var snapshot = Localize(await _editor.GetOnlineResultsSnapshotAsync(day.Id, ct)) with
        {
            TeamStandings = await CurrentStandingsAsync(ct),
        };
        await _publishGate.WaitAsync(ct);
        try
        {
            await _publisher.PublishAsync(publish, _api, snapshot, ct);
        }
        finally
        {
            _publishGate.Release();
        }

        ReportSuccess();

        var finished = snapshot.Rows.Count(r => r.Place is not null);
        if (!_firstTickLogged)
        {
            // One line per run in the activity log that the site really got the results (not just «started»).
            _firstTickLogged = true;
            _log.Info($"Online results: day {day.Number} published ({snapshot.Rows.Count} rows, {finished} placed, " +
                $"{snapshot.Teams.Count} relay teams)");
        }
        AppendLog(TickText(day.Number, snapshot));

        // Note (once, until it changes) how many runners are online without a start number — published under a
        // stand-in key and shown without a number, so a forgotten number is still noticed.
        if (snapshot.Unnumbered != _lastUnnumbered)
        {
            _lastUnnumbered = snapshot.Unnumbered;
            if (snapshot.Unnumbered > 0)
                AppendLog(string.Format(
                    Localization.Get("OnlineResults.Log.Unnumbered"), snapshot.Unnumbered));
        }

        var duplicates = DuplicatesText(snapshot);
        if (duplicates != _lastDuplicates)
        {
            _lastDuplicates = duplicates;
            if (duplicates.Length > 0)
                AppendLog(string.Format(Localization.Get("OnlineResults.Log.DuplicateNumbers"), day.Number, duplicates));
        }

        if (snapshot.Teams.Count > 0)
            AppendLog(string.Format(Localization.Get("OnlineResults.Log.Teams"), day.Number, snapshot.Teams.Count));
        if (_publisher.TeamsUnsupported && !_teamsUnsupportedLogged)
        {
            _teamsUnsupportedLogged = true;
            AppendLog(Localization.Get("OnlineResults.Log.TeamsUnsupported"));
        }
        if (_publisher.ExtraUnsupported && !_extraUnsupportedLogged)
        {
            _extraUnsupportedLogged = true;
            AppendLog(Localization.Get("OnlineResults.Log.ExtraUnsupported"));
        }
        if (_publisher.ScoreUnsupported && !_scoreUnsupportedLogged)
        {
            _scoreUnsupportedLogged = true;
            AppendLog(Localization.Get("OnlineResults.Log.ScoreUnsupported"));
        }
        NoteStandings(snapshot.TeamStandings);

        UpdateActivityStatus();
    }

    // --- Team standings online

    // Set by any data change of the publication's competition; the next tick recomputes the standings.
    private volatile bool _standingsDirty = true;
    private OnlineTeamStandings? _standingsCache;
    private string? _lastStandingsNote;
    private bool _standingsUnsupportedLogged;

    // The published team standings: the cached ones unless the competition's data changed since they were computed.
    private async Task<OnlineTeamStandings> CurrentStandingsAsync(CancellationToken ct)
    {
        if (!_standingsDirty && _standingsCache is { } cached)
            return cached;
        _standingsDirty = false; // a change while computing marks it again
        try
        {
            _standingsCache = await _editor.GetOnlineTeamStandingsAsync(ct);
        }
        catch
        {
            _standingsDirty = true;
            throw;
        }
        return _standingsCache;
    }

    // Which standings are online, logged when that set changes; the «no team_standings table» warning once per app run.
    private void NoteStandings(OnlineTeamStandings? standings)
    {
        if (standings is null)
            return;
        if (standings.Standings.Count > 0 && _publisher.StandingsUnsupported)
        {
            if (!_standingsUnsupportedLogged)
            {
                _standingsUnsupportedLogged = true;
                AppendLog(Localization.Get("OnlineResults.Log.StandingsUnsupported"));
            }
            return;
        }
        var note = string.Join(", ", standings.Standings.Select(s => $"«{s.Name}» ({s.Teams.Count})"));
        if (note == _lastStandingsNote)
            return;
        _lastStandingsNote = note;
        if (note.Length > 0)
            AppendLog(string.Format(Localization.Get("OnlineResults.Log.Standings"), note));
    }

    // Whether this run's first successful tick is already in the activity log.
    private bool _firstTickLogged;

    // The «no relay_teams table» / «no results.extra / results.score column» warnings are logged once per app run.
    private bool _teamsUnsupportedLogged;
    private bool _extraUnsupportedLogged;
    private bool _scoreUnsupportedLogged;

    // Extra column labels (plugin columns, additional fields) arrive as localization keys; the site gets the text.
    private OnlineResultsSnapshot Localize(OnlineResultsSnapshot snapshot) =>
        snapshot.ExtraColumns.Count == 0
            ? snapshot
            : snapshot with
            {
                ExtraColumns = snapshot.ExtraColumns.Select(c => c with { Label = Localization.Get(c.Label) }).ToList(),
            };

    // The duplicate-number warning last logged, so it repeats only when the set changes.
    private string _lastDuplicates = string.Empty;

    private static string DuplicatesText(OnlineResultsSnapshot snapshot) =>
        snapshot.DuplicateNumbers is { Count: > 0 } d ? string.Join("; ", d) : string.Empty;

    // --- Full reload

    /// <summary>
    /// «Перезавантажити результати за всі дні»: deletes everything this competition has online (results, groups,
    /// days) and uploads every day afresh. Clears rows left under stale keys — e.g. old numbers after bibs were
    /// re-assigned — which the regular upsert-only tick never removes. Works whether or not publishing is on.
    /// </summary>
    [RelayCommand]
    private async Task ReloadAllDaysAsync()
    {
        if (IsReloading || _session.CurrentEvent is null)
            return;

        _api = await _appSettings.GetOnlineApiSettingsAsync();
        IsConnectionConfigured = _api.IsReadyToPublish;
        if (!_api.IsReadyToPublish)
        {
            AppendLog(Localization.Get("OnlineResults.Log.NotConfigured"));
            return;
        }

        var confirm = new ConfirmDialogViewModel(
            Localization,
            "OnlineResults.Reload.Confirm.Title",
            "OnlineResults.Reload.Confirm.Message",
            confirmKey: "OnlineResults.Reload.Confirm.Ok")
        {
            MessageArgs = [Slug.Trim()]
        };
        if (!await _dialogs.ConfirmAsync(confirm))
            return;

        IsReloading = true;
        _log.Action("Online results: full reload of all days");
        AppendLog(Localization.Get("OnlineResults.Log.ReloadStarted"));
        try
        {
            // Flush pending option edits first so the reload publishes what the page shows.
            _autoSaveCts?.Cancel();
            await PersistAsync();

            await Task.Run(async () =>
            {
                var publish = await _editor.GetOnlinePublishSettingsAsync();
                if (publish is null || string.IsNullOrWhiteSpace(publish.Slug))
                {
                    AppendLog(Localization.Get("OnlineResults.Log.ReloadNoSlug"));
                    return;
                }

                var days = (await _editor.GetDaysAsync()).OrderBy(d => d.Number).ToList();

                await _publishGate.WaitAsync();
                try
                {
                    await _publisher.ClearEventAsync(_api, publish.Slug);
                    AppendLog(Localization.Get("OnlineResults.Log.ReloadCleared"));

                    // The team standings go once, with the first day.
                    var standings = (OnlineTeamStandings?)await _editor.GetOnlineTeamStandingsAsync();
                    foreach (var day in days)
                    {
                        var snapshot = Localize(await _editor.GetOnlineResultsSnapshotAsync(day.Id)) with { TeamStandings = standings };
                        standings = null;
                        await _publisher.PublishAsync(publish, _api, snapshot);

                        AppendLog(TickText(day.Number, snapshot));
                        if (DuplicatesText(snapshot) is { Length: > 0 } dup)
                            AppendLog(string.Format(Localization.Get("OnlineResults.Log.DuplicateNumbers"), day.Number, dup));
                    }
                }
                finally
                {
                    _publishGate.Release();
                }

                AppendLog(string.Format(Localization.Get("OnlineResults.Log.ReloadDone"), days.Count));
            });
        }
        catch (Exception ex)
        {
            AppendLog(string.Format(Localization.Get("OnlineResults.Log.ReloadFailed"), DescribeFailure(ex)));
            _log.Error("Online results: full reload failed", ex);
        }
        finally
        {
            IsReloading = false;
        }
    }

    // «День N: учасників X, результатів Y»; a relay day's teams go to their own table, so it counts them instead
    // («естафетних команд X, результатів Y») — and both on a day with individual and relay groups.
    private string TickText(int dayNumber, OnlineResultsSnapshot snapshot)
    {
        var placed = snapshot.Rows.Count(r => r.Place is not null);
        if (snapshot.Teams.Count == 0)
            return string.Format(Localization.Get("OnlineResults.Log.Tick"), dayNumber, snapshot.Rows.Count, placed);
        var teamsPlaced = snapshot.Teams.Count(t => t.Place is not null);
        return snapshot.Rows.Count == 0
            ? string.Format(Localization.Get("OnlineResults.Log.TickRelay"), dayNumber, snapshot.Teams.Count, teamsPlaced)
            : string.Format(Localization.Get("OnlineResults.Log.TickMixed"), dayNumber, snapshot.Rows.Count, placed,
                snapshot.Teams.Count, teamsPlaced);
    }

    // The last un-numbered count noted, so the note is logged only when it changes (not on every tick). Reset when
    // publishing (re)starts so a fresh run notes it again.
    private int _lastUnnumbered = -1;

    // --- Top-bar background activity

    private void ShowActivity()
    {
        IsPaused = false;
        _activity = new OnlineResultsActivity(
            Localization,
            pause: PausePublishing,
            resume: ResumePublishing,
            stop: StopPublishing,
            openSettings: () => NavigateToSelfRequested?.Invoke(this, EventArgs.Empty));
        UpdateActivityStatus();
        _activities.Register(_activity);
    }

    private void HideActivity()
    {
        IsPaused = false;
        if (_activity is null)
            return;
        _activities.Unregister(_activity);
        _activity = null;
    }

    private void PausePublishing()
    {
        if (!IsPublishing || IsPaused)
            return;
        IsPaused = true;
        UpdateActivityStatus();
    }

    private void ResumePublishing()
    {
        if (!IsPublishing || !IsPaused)
            return;
        IsPaused = false;
        UpdateActivityStatus();
    }

    // --- Failure reporting

    // How many ticks in a row have failed. Drives both the log wording (the reason is spelled out once, then
    // only a compact "attempt N" line, so a long outage doesn't flood the log) and the top-bar status.
    private int _consecutiveFailures;

    // The failure reason currently being reported, so a repeat of the SAME problem stays quiet.
    private string? _lastFailureKey;

    private void ReportFailure(Exception ex)
    {
        _consecutiveFailures++;

        var (key, detail) = FailureOf(ex);

        if (key != _lastFailureKey)
        {
            // First time we hit this particular problem — spell it out, with the technical detail after it. The
            // activity log gets it too (once per problem): the page's own log is gone when the app closes, and a
            // race-day question «did the site update?» is answered from events/logs.
            _lastFailureKey = key;
            _log.Info($"Online results: publishing failed ({key[(key.LastIndexOf('.') + 1)..]}): {detail}");
            AppendLog(string.Format(
                Localization.Get("OnlineResults.Log.Error"),
                $"{Localization.Get(key)} ({detail})"));
        }
        else
        {
            AppendLog(string.Format(
                Localization.Get("OnlineResults.Log.Error.Repeat"), _consecutiveFailures));
        }

        UpdateActivityStatus();
    }

    private void ReportSuccess()
    {
        if (_consecutiveFailures > 0)
        {
            var failed = _consecutiveFailures;
            _consecutiveFailures = 0;
            _lastFailureKey = null;
            AppendLog(string.Format(Localization.Get("OnlineResults.Log.Recovered"), failed));
            _log.Info($"Online results: publishing recovered after {failed} failed tick(s)");
        }

        UpdateActivityStatus();
    }

    private static (string Key, string Detail) FailureOf(Exception ex) => ex is PublishException pe
        ? (FailureKeyOf(pe.Kind), pe.Detail)
        : ("OnlineResults.Log.Error.Unknown", Flatten(ex));

    private string DescribeFailure(Exception ex)
    {
        var (key, detail) = FailureOf(ex);
        return $"{Localization.Get(key)} ({detail})";
    }

    private static string FailureKeyOf(PublishFailureKind kind) => kind switch
    {
        PublishFailureKind.NoDns => "OnlineResults.Log.Error.NoDns",
        PublishFailureKind.NoConnection => "OnlineResults.Log.Error.NoConnection",
        PublishFailureKind.Timeout => "OnlineResults.Log.Error.Timeout",
        PublishFailureKind.Unauthorized => "OnlineResults.Log.Error.Unauthorized",
        PublishFailureKind.ServerError => "OnlineResults.Log.Error.ServerError",
        PublishFailureKind.BadRequest => "OnlineResults.Log.Error.BadRequest",
        _ => "OnlineResults.Log.Error.Unknown",
    };

    // Non-publish exceptions (e.g. a snapshot read) still deserve their inner cause, not just the outer message.
    private static string Flatten(Exception ex)
    {
        var parts = new List<string>();
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            var m = e.Message.Trim();
            if (m.Length > 0 && !parts.Contains(m))
                parts.Add(m);
        }
        return string.Join(" → ", parts);
    }

    // Called from the publish loop's pool thread as well as the UI thread; the activity's State/StatusText
    // back top-bar visuals, so always apply them on the UI thread (AppendLog does the same).
    private void UpdateActivityStatus()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(UpdateActivityStatus);
            return;
        }

        if (_activity is null)
            return;

        // A stalled publish must not look healthy in the top bar: while ticks are failing, both the status
        // line AND the activity's state say so — Failing turns the top-bar glyph and badge red, so the
        // problem is visible without opening the flyout. A paused activity keeps Paused (the user's choice).
        if (_consecutiveFailures > 0 && !IsPaused)
        {
            _activity.State = BackgroundActivityState.Failing;
            _activity.StatusText = string.Format(
                Localization.Get("Activity.OnlineResults.StatusFailing"), Slug, _consecutiveFailures);
            return;
        }

        _activity.State = IsPaused ? BackgroundActivityState.Paused : BackgroundActivityState.Running;
        var key = IsPaused ? "Activity.OnlineResults.StatusPaused" : "Activity.OnlineResults.Status";
        _activity.StatusText = string.Format(Localization.Get(key), Slug, _api.IntervalSeconds);
    }

    // --- Live spectator preview

    // The active day's computed snapshot the preview builds from (the SAME data the publisher sends), loaded
    // ONCE per day and cached so a column/toggle change re-renders the preview without a DB read. Cleared on a
    // session/day change (see the SessionChanged handler in the ctor).
    private OnlineResultsSnapshot? _previewSource;
    private Guid _previewSourceDay;

    // Debounce: a burst of toggles (or dragging) coalesces into ONE preview rebuild once the user pauses,
    // instead of rebuilding the preview grid on every change. Each request restarts the timer.
    private const int PreviewDebounceMs = 180;
    private CancellationTokenSource? _previewDebounceCts;

    /// <summary>Moves a column next to another in the editor's list (drag-reorder from the preview header). Keys
    /// are the stable <see cref="ResultColumnInfo.Key"/>. The editor's Changed then re-renders the preview.</summary>
    public void MoveColumnByKey(string draggedKey, string targetKey, bool insertAfter)
    {
        var dragged = Columns.Columns.FirstOrDefault(c => c.Key == draggedKey);
        var target = Columns.Columns.FirstOrDefault(c => c.Key == targetKey);
        Columns.MoveColumn(dragged, target, insertAfter);
    }

    private void RequestPreviewRefresh(bool immediate = false)
    {
        _previewDebounceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _previewDebounceCts = cts;
        _ = RefreshPreviewAsync(immediate ? 0 : PreviewDebounceMs, cts.Token);
    }

    // Re-renders the preview for the active day, debounced. The snapshot load is the only DB hit (off the UI
    // thread, once per day); the layout/format work is cheap; the visual apply is on the UI thread.
    private async Task RefreshPreviewAsync(int delayMs, CancellationToken ct)
    {
        try
        {
            if (delayMs > 0)
                await Task.Delay(delayMs, ct);

            if (_session.CurrentEvent is null || _session.CurrentDay is not { } day)
            {
                ApplyPreview(null);
                return;
            }

            if (_previewSource is null || _previewSourceDay != day.Id)
            {
                var source = await Task.Run(() => _editor.GetOnlineResultsSnapshotAsync(day.Id, ct), ct);
                ct.ThrowIfCancellationRequested();
                _previewSource = source;
                _previewSourceDay = day.Id;
                // The day's extra columns (plugin columns, additional fields) join the column editor; the built-in
                // ones the day cannot fill («Наростаючий» without a relay, «Бали» without a scored format) leave it.
                Columns.SetExtraColumns(source.ExtraColumns);
                Columns.SetInapplicable(source.InapplicableColumns);
            }

            ApplyPreview(_previewSource);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppendLog(string.Format(Localization.Get("OnlineResults.Log.Error"), Flatten(ex)));
        }
    }

    // The preview is a MOCK-UP, not the whole page — cap the total body rows so the visual tree stays small.
    private const int PreviewTotalRowCap = 10;
    private const int PreviewPerGroupCap = 10;

    // Fills Preview from the day's snapshot + the editor's current column layout: the large-screen columns in
    // order (small-screen-hidden ones badged), and each group's rows (placed finishers first) formatted per
    // column. A column shown only on the small screen is still drawn (so it's visible for reordering) but always
    // carries the phone badge concept via ShownOnSmall.
    private void ApplyPreview(OnlineResultsSnapshot? snapshot)
    {
        Preview.Columns.Clear();
        Preview.Sections.Clear();

        // The columns the preview draws = everything visible on at least one screen, in the editor's order, but
        // the ones the day cannot fill. The preview shows personal results only, where «Наростаючий» (a relay leg's
        // running time) is always blank.
        var visible = Columns.Columns
            .Where(c => (c.Lg || c.Sm) && c.IsApplicable && c.Column != ResultColumn.Cumulative)
            .ToList();

        if (snapshot is null || !snapshot.HasData || visible.Count == 0)
        {
            Preview.Title = string.Empty;
            Preview.Subtitle = string.Empty;
            Preview.IsEmpty = true;
            Preview.RaiseChanged();
            return;
        }

        Preview.Title = Title;
        Preview.Subtitle = Subtitle;

        foreach (var c in visible)
            Preview.Columns.Add(new OnlinePreviewColumn(c.Key, c.Label, c.Column, ShownOnSmall: c.Sm));

        // Group the day's rows by group, in the snapshot's group order.
        var byGroup = snapshot.Rows
            .GroupBy(r => r.GroupName, OrientPyx.Plugins.Sdk.Toolkit.TextKey.Comparer)
            .ToDictionary(g => g.Key, g => g.ToList(), OrientPyx.Plugins.Sdk.Toolkit.TextKey.Comparer);

        var remaining = PreviewTotalRowCap;
        foreach (var group in snapshot.Groups)
        {
            if (remaining <= 0)
                break;
            if (!byGroup.TryGetValue(group.Name, out var rows) || rows.Count == 0)
                continue;

            // Leader's clean time for the «Відставання» column.
            var leader = rows
                .Where(r => r.Place is not null && r.ResultTime is not null && !r.OutOfCompetition)
                .OrderBy(r => r.ResultTime!.Value)
                .Select(r => r.ResultTime)
                .FirstOrDefault();

            var ordered = rows
                .OrderBy(r => r.Place ?? int.MaxValue)
                .ThenBy(r => r.ResultTime ?? TimeSpan.MaxValue)
                .ThenBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            var take = Math.Min(Math.Min(PreviewPerGroupCap, remaining), ordered.Count);
            var previewRows = new List<OnlinePreviewRow>(take);
            for (var i = 0; i < take; i++)
                previewRows.Add(BuildPreviewRow(ordered[i], visible, leader));
            remaining -= take;

            var facts = BuildGroupFacts(group);
            Preview.Sections.Add(new OnlinePreviewSection(group.Name, facts, previewRows));
        }

        Preview.IsEmpty = Preview.Sections.Count == 0 || Preview.Sections.All(s => s.Rows.Count == 0);
        Preview.RaiseChanged();
    }

    private static string BuildGroupFacts(OnlineGroup g)
    {
        var parts = new List<string>(2);
        if (g.ControlCount is { } cc && cc > 0)
            parts.Add($"{cc} КП");
        if (g.DistanceKm is { } km && km > 0)
            parts.Add($"{km.ToString("0.#", CultureInfo.InvariantCulture)} км");
        return string.Join("  ·  ", parts);
    }

    // Formats one result row into the visible columns, parallel to the column list — mirrors the values the
    // spectator frontend renders from the published fields.
    private OnlinePreviewRow BuildPreviewRow(OnlineResultRow r, IReadOnlyList<OnlineColumnItem> columns, TimeSpan? leader)
    {
        var placed = r.Place is not null && !r.OutOfCompetition;
        var values = new List<string>(columns.Count);

        foreach (var col in columns)
            values.Add(col.Column switch
            {
                ResultColumn.Place => r.OutOfCompetition ? "П/К" : r.Place?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                ResultColumn.FullName => r.FullName,
                ResultColumn.Bib => r.Bib?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                ResultColumn.Birth => r.Birth,
                ResultColumn.Qual => r.Qual,
                ResultColumn.Team => r.Team,
                ResultColumn.Club => r.Club,
                ResultColumn.Region => r.Region,
                ResultColumn.StartTime => FormatClock(r.StartTime),
                ResultColumn.ResultTime => r.Status == FinishStatus.Ok ? FormatSpan(r.ResultTime) : string.Empty,
                ResultColumn.Gap => placed && leader is { } l && r.ResultTime is { } rt && rt > l
                    ? "+" + FormatSpan(rt - l)
                    : string.Empty,
                ResultColumn.Status => PreviewStatusText(r),
                ResultColumn.Score => r.Score?.ToString(CultureInfo.InvariantCulture) ?? string.Empty,
                ResultColumn.Points => r.Points?.ToString("0.##", CultureInfo.InvariantCulture) ?? string.Empty,
                ResultColumn.Extra => r.Extra.TryGetValue(col.Key, out var extra) ? extra : string.Empty,
                _ => string.Empty,
            });

        return new OnlinePreviewRow(values, Unplaced: r.Place is null || r.OutOfCompetition);
    }

    // The short status shown for an unplaced run; blank for a clean finish (its time is in the result column).
    private static string PreviewStatusText(OnlineResultRow r) => r.Status switch
    {
        FinishStatus.Dns => "DNS",
        FinishStatus.Mp => "MP",
        FinishStatus.Ovt => "OVT",
        FinishStatus.Dnf => "DNF",
        FinishStatus.Dsq => "DSQ",
        FinishStatus.Ok => string.Empty,
        _ => r.HasReadout ? string.Empty : "на дистанції",
    };

    private static string FormatSpan(TimeSpan? t) =>
        t is { } v ? (v.TotalHours >= 1
            ? v.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : v.ToString(@"m\:ss", CultureInfo.InvariantCulture))
        : string.Empty;

    private static string FormatClock(TimeSpan? t) =>
        t is { } v ? v.ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture) : string.Empty;

    // Appends a timestamped line to the log, trimming the oldest when it grows too long. Safe from a pool
    // thread (the publish loop calls it): it marshals onto the UI thread, since LogLines backs the UI.
    private void AppendLog(string message)
    {
        var line = $"[{DateTime.Now:HH:mm:ss}] {message}";
        if (Dispatcher.UIThread.CheckAccess())
            AppendLogCore(line);
        else
            Dispatcher.UIThread.Post(() => AppendLogCore(line));
    }

    private void AppendLogCore(string line)
    {
        LogLines.Add(line);
        while (LogLines.Count > MaxLogLines)
            LogLines.RemoveAt(0);
        OnPropertyChanged(nameof(LogText));
    }
}
