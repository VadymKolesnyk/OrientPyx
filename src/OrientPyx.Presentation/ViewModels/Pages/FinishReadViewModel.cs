using OrientPyx.BusinessLogic.Services.Text;
using System.Collections.ObjectModel;
using System.IO;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.Services.Undo;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.ViewModels.Shared;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// Finish read-out log for the CURRENT competition day. Watches a readout CSV (default
/// <c>day{N}/event.csv</c>) every N seconds as a background process — like the chip rental auto-read —
/// and appends each newly-read chip to a non-editable per-day log. Each row resolves to the participant
/// who holds that chip on the day (number / ПІБ / group), or a "невідомий" marker when unrecognised.
/// Re-running the read never doubles rows: a record already logged (by content) is skipped.
/// </summary>
public sealed partial class FinishReadViewModel : PageViewModelBase
{
    private const string DefaultReadoutFileName = "event.csv";

    /// <summary>Joins the parts of a repeat-read key; a control character so it can't occur in the data.</summary>
    private const string Separator = "\u0001";

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IReadoutParserSelector _readoutParsers;
    private readonly IFileReadoutPoller _poller;
    private readonly IBusyService _busy;
    private readonly IDialogService _dialogs;
    private readonly IBackgroundActivityService _activities;
    private readonly IAppSettingsService _appSettings;
    private readonly ISplitPrintService _printer;
    private readonly IActivityLog _log;
    private readonly IDayLockService _dayLock;
    private readonly IEventFiles _eventFiles;
    private readonly IUiPreferencesService _preferences;
    private readonly IToastService _toasts;
    private readonly IDesktopAlerts _alerts;
    private readonly AutoBackupService _backups;

    /// <summary>The day's head count from the last load — shown under the table and in the top-bar activity.</summary>
    private FinishReadoutCounts _counts = FinishReadoutCounts.Empty;

    /// <summary>Top-bar activity handle while auto-read runs; null when off.</summary>
    private FinishReadActivity? _activity;

    /// <summary>The app-level readout format, refreshed on load; drives which "no file" hint is shown.</summary>
    private ReadoutType _readoutType = ReadoutType.SportIdent;

    /// <summary>
    /// The read-outs this watch has already seen in the file, keyed by content + read mark. The watched
    /// file is re-read WHOLE every tick, so every already-logged row comes back as a duplicate each time;
    /// what separates a genuine repeat read is the READ MARK ("Read on" / "read at"), which the timing
    /// system stamps afresh each time a chip is put on the station. So the same row re-read a hundred
    /// times keeps one key, while a runner reading out a second time — same start, finish and punches —
    /// arrives with a new mark and prints once. Primed (without printing) on the first tick of a watch,
    /// so the log's existing rows don't all print at once. Touched only from the poller's loop.
    /// </summary>
    private readonly HashSet<string> _seenInFile = new(StringComparer.Ordinal);

    /// <summary>False until the first tick of the current watch has primed <see cref="_seenInFile"/>.</summary>
    private bool _fileSeenPrimed;

    public FinishReadViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IReadoutParserSelector readoutParsers,
        IFileReadoutPoller poller,
        IBusyService busy,
        IDialogService dialogs,
        IBackgroundActivityService activities,
        IAppSettingsService appSettings,
        ISplitPrintService printer,
        IActivityLog log,
        IUiPreferencesService preferences,
        ITableLayoutStore layoutStore,
        IDayLockService dayLock,
        IDataChangeBus bus,
        IWorkspaceMode mode,
        IEventFiles eventFiles,
        IToastService toasts,
        IDesktopAlerts alerts,
        ReadoutSourceViewModel readoutSource,
        IUndoHistory undo,
        AutoBackupService backups)
        : base(localization)
    {
        UseUndo(undo);
        _backups = backups;
        ReadoutSource = readoutSource;
        readoutSource.ModeChanged += OnReadoutSourceModeChanged;
        UseDayLock(dayLock);
        _dayLock = dayLock;
        LayoutStore = layoutStore;
        _editor = editor;
        _session = session;
        _readoutParsers = readoutParsers;
        _poller = poller;
        _busy = busy;
        _dialogs = dialogs;
        _activities = activities;
        _appSettings = appSettings;
        _printer = printer;
        _log = log;
        _eventFiles = eventFiles;
        _preferences = preferences;
        _toasts = toasts;
        _alerts = alerts;
        // The head count's labels follow the language like everything else.
        localization.PropertyChanged += (_, _) =>
        {
            RefreshCounts();
            UpdateActivityStatus();
            RaiseAutoReadSummary();
        };
        // Live data: everything a log row and its splits are judged from.
        ObserveData(bus, session, mode,
            DataArea.Readouts, DataArea.ParticipantDays, DataArea.Participants, DataArea.Groups, DataArea.GroupDaySettings,
            DataArea.ControlPoints, DataArea.CourseVariants, DataArea.Relay, DataArea.Chips, DataArea.Days, DataArea.Settings);

        // Singleton VM: reload on every session change. The watch belongs to the competition and day it was started
        // on — another competition stops it; another day on the pages does not (it keeps reading into its own day,
        // see _autoReadDay); LoadAsync stops it when its day was closed or deleted. SessionChanged may be raised on
        // a pool thread, so marshal onto the UI thread.
        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (AutoReadEnabled && !string.Equals(_autoReadEvent, _session.CurrentEvent?.FolderPath, StringComparison.Ordinal))
                StopAutoRead();
            LoadAsync().Forget();
        });

        Splits = new FinishSplitsViewModel(localization, preferences);
    }

    public override string NavKey => "Nav.FinishRead";

    /// <inheritdoc />
    /// <remarks>The dialogs (clock offsets) write into the session's day.</remarks>
    public override Guid? UndoDayId => _session.CurrentDay?.Id;
    public override string TitleKey => "Page.FinishRead.Title";
    public override string TextKey => "Page.FinishRead.Text";

    /// <summary>Raised when the user clicks "go to settings" on the top-bar activity — asks the shell to show this page.</summary>
    public event EventHandler? NavigateToSelfRequested;

    /// <summary>The per-competition table-view store, bound by the log table so its column
    /// order/width/visibility persist to <c>events/&lt;id&gt;/views.json</c>.</summary>
    public ITableLayoutStore LayoutStore { get; }

    /// <summary>The day's read log, newest at the bottom (ordered by sequence). Read-only rows.</summary>
    public ObservableCollection<FinishReadRowViewModel> Readouts { get; } = [];

    /// <summary>The passage/splits panel under the table, filled for the selected row (see <see cref="SelectedReadout"/>).</summary>
    public FinishSplitsViewModel Splits { get; }

    /// <summary>The currently selected log row; selecting one loads its splits, deselecting clears them.</summary>
    [ObservableProperty]
    private FinishReadRowViewModel? _selectedReadout;

    /// <summary>The competition's rental-chip numbers, so the chip column bold-reds a non-rental chip
    /// the same way the participants table does.</summary>
    public RentalChipRegistry RentalChips { get; } = new();

    /// <summary>Selectable days for the top-right day picker.</summary>
    public ObservableCollection<DayOption> DayOptions { get; } = [];

    [ObservableProperty]
    private DayOption? _selectedDay;

    /// <summary>Day picker is shown only when the competition has more than one day.</summary>
    public bool ShowDaySelector => DayOptions.Count > 1;

    /// <summary>
    /// True when the current day scores points (rogaine, or any group overriding to a scored format) —
    /// drives the table's optional «Бали» column. Raised so the View rebuilds its bands when it flips.
    /// </summary>
    [ObservableProperty]
    private bool _showScoreColumn;

    /// <summary>True when the current day has relay teams — drives the «Команда» column after «ПІБ». Raised so the
    /// View rebuilds its bands when it flips.</summary>
    [ObservableProperty]
    private bool _showTeamColumn;

    // --- Auto-read panel (in-memory only; never persisted, per the session rule)

    [ObservableProperty]
    private bool _isAutoReadExpanded = true;

    [ObservableProperty]
    private string _autoReadFilePath = string.Empty;

    [ObservableProperty]
    private int _autoReadIntervalSeconds = 1;

    [ObservableProperty]
    private bool _autoReadEnabled;

    [ObservableProperty]
    private bool _isAutoReadPaused;

    /// <summary>
    /// When on, each newly-read row is printed to the configured printer as it arrives (the same split
    /// printout the «друк» action makes). In-memory only, like the rest of the auto-read panel. Silent:
    /// it never opens the settings modal — a tick with no printer configured just skips printing.
    /// </summary>
    [ObservableProperty]
    private bool _autoPrintEnabled;

    /// <summary>
    /// «Налаштування сповіщень» (the bell on the auto-read panel): the toast and sound for a rental chip due back, the
    /// sound for an unknown chip, the taskbar flash. Unlike the rest of the panel they are remembered across runs, on
    /// this computer (<see cref="IUiPreferencesService"/>): the operator's standing choice for its speakers and screen.
    /// </summary>
    [RelayCommand]
    private Task OpenAlertSettingsAsync()
        => _dialogs.ShowFinishAlertsAsync(new FinishAlertsViewModel(Localization, _preferences, _alerts, _toasts));

    /// <summary>
    /// The head count shown in the table's status bar: runners read out, still on course and (when any) unknown
    /// chips. Blank while no day is selected.
    /// </summary>
    [ObservableProperty]
    private string _statusInfo = string.Empty;

    /// <summary>
    /// A localized problem shown as a banner on the auto-read panel, set when the watched file is
    /// missing or is not a Config+ card-readout export; empty when there's nothing to report.
    /// </summary>
    [ObservableProperty]
    private string _autoReadError = string.Empty;

    /// <summary>True when <see cref="AutoReadError"/> has text — drives the banner's visibility.</summary>
    public bool HasAutoReadError => !string.IsNullOrEmpty(AutoReadError);

    partial void OnAutoReadErrorChanged(string value) => OnPropertyChanged(nameof(HasAutoReadError));

    /// <summary>
    /// Drives the note explaining that the auto-read fields are dead because the day is closed. Only
    /// while the panel is open — collapsed there is nothing greyed out to explain.
    /// </summary>
    public bool ShowAutoReadDayLockedNote => IsAutoReadExpanded && IsDayLocked;

    partial void OnIsAutoReadExpandedChanged(bool value)
    {
        OnPropertyChanged(nameof(ShowAutoReadDayLockedNote));
        RaiseAutoReadSummary();
    }

    // ── The folded panel's status line

    /// <summary>When the running watch last logged a chip; null until its first one.</summary>
    [ObservableProperty]
    private DateTime? _lastReadAt;

    partial void OnLastReadAtChanged(DateTime? value) => RaiseAutoReadSummary();
    partial void OnAutoPrintEnabledChanged(bool value) => RaiseAutoReadSummary();
    partial void OnIsAutoReadPausedChanged(bool value) => RaiseAutoReadSummary();

    /// <summary>Folded while the auto-read runs: the title gives way to its state.</summary>
    public bool ShowAutoReadSummary => AutoReadEnabled && !IsAutoReadExpanded;

    public bool IsAutoReadRunning => AutoReadEnabled && !IsAutoReadPaused;

    /// <summary>«Зчитка йде · event.csv · остання 10:52:40 · автодрук увімкнено».</summary>
    public string AutoReadSummary => string.Join("  ·  ", new[]
    {
        Localization.Get(IsAutoReadPaused ? "FinishRead.AutoRead.Summary.Paused" : "FinishRead.AutoRead.Summary.Running"),
        string.IsNullOrWhiteSpace(AutoReadFilePath) ? string.Empty : Path.GetFileName(AutoReadFilePath),
        LastReadAt is { } at
            ? string.Format(Localization.Get("FinishRead.AutoRead.Summary.Last"), at.ToString("HH:mm:ss"))
            : Localization.Get("FinishRead.AutoRead.Summary.None"),
        Localization.Get(AutoPrintEnabled ? "FinishRead.AutoRead.Summary.PrintOn" : "FinishRead.AutoRead.Summary.PrintOff")
    }.Where(p => p.Length > 0));

    private void RaiseAutoReadSummary()
    {
        OnPropertyChanged(nameof(ShowAutoReadSummary));
        OnPropertyChanged(nameof(IsAutoReadRunning));
        OnPropertyChanged(nameof(AutoReadSummary));
    }

    // True while LoadAsync syncs SelectedDay to the session, so the setter does NOT call
    // SetCurrentDayAsync (which would re-raise SessionChanged → LoadAsync in a loop).
    private bool _syncingDay;

// --- Split printout
    /// <summary>«Запустити зчитку» / «Зупинити зчитку».</summary>
    [RelayCommand]
    private void StartStopAutoRead()
    {
        if (!AutoReadEnabled && StationUse.Holder(_activities, ReadoutSource) is { } holder)
        {
            StationUse.Explain(_toasts, Localization, holder);
            return;
        }
        AutoReadEnabled = !AutoReadEnabled;
    }

    [RelayCommand]
    private void ToggleAutoRead() => IsAutoReadExpanded = !IsAutoReadExpanded;

    // Wipes the current day's finish-read log after a confirmation and a backup copy of the competition, then reloads (clearing the splits
    // panel along with the empty selection). A no-op when no day is selected or the log is already empty.
    [RelayCommand]
    private async Task ClearReadoutsAsync()
    {
        if (_session.CurrentDay is null || Readouts.Count == 0 || !await EnsureDayEditableAsync())
            return;

        var confirmed = await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
            Localization,
            titleKey: "FinishRead.Clear.ConfirmTitle",
            messageKey: "FinishRead.Clear.ConfirmMessage"));
        if (!confirmed)
            return;

        string? copy = null;
        try
        {
            copy = (await _busy.RunAsync(() => _backups.BackupBeforeClearAsync()))?.Path;
        }
        catch (Exception ex)
        {
            // A full disk, a missing folder, a lost host: the judge decides whether to clear without a copy.
            var anyway = await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
                Localization, "FinishRead.Clear.ConfirmTitle", "FinishRead.Clear.CopyFailed.Message", "FinishRead.Clear.WithoutCopy")
            {
                MessageArgs = [ex.Message]
            });
            if (!anyway)
                return;
        }

        await _busy.RunAsync(() => _editor.ClearFinishReadoutsAsync());
        if (copy is not null)
            _toasts.Show(Localization.Get("FinishRead.Clear.ConfirmTitle"),
                string.Format(Localization.Get("FinishRead.Clear.CopySaved"), copy));
        // The rows those keys pointed at are gone; the file's records will be logged as new reads again.
        ResetSeenInFile();
        await LoadAsync();
    }

    /// <inheritdoc />
    /// <remarks>
    /// The watch keeps running (the file is this machine's); LoadAsync merges the fresh rows into the existing
    /// ones (<see cref="RowSync"/>), so the selected row — and the splits panel under it — stay put. The read-out
    /// poller reloads the same way on every new read.
    /// </remarks>
    protected override Task ReloadAsync(CancellationToken cancellationToken = default) => LoadAsync();

    /// <summary>Reloads the day picker and the current day's log. Called when the page is shown.</summary>
    public async Task LoadAsync()
    {
        var hasDay = _session.CurrentDay is not null;
        var (days, log, chips, usesScore, readoutType) = await _busy.RunAsync(async () =>
        {
            var d = await _editor.GetDaysAsync();
            var l = hasDay ? await _editor.GetFinishReadoutLogAsync() : new FinishReadoutLog([], FinishReadoutCounts.Empty);
            var c = await _editor.GetRentalChipsAsync();
            var s = hasDay && await _editor.CurrentDayUsesScoreAsync();
            var rt = await _appSettings.GetReadoutTypeAsync();
            return (d, l, c, s, rt);
        });
        var rows = log.Rows;
        RentalChips.Reset(chips.Select(c => c.Number));
        ShowScoreColumn = usesScore;
        ShowTeamColumn = log.HasRelayTeams;
        _readoutType = readoutType;
        _counts = hasDay ? log.Counts : FinishReadoutCounts.Empty;
        RefreshCounts();
        UpdateActivityStatus();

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
        RefreshDayLock();
        OnPropertyChanged(nameof(ShowAutoReadDayLockedNote));

        // The running watch's own day: follow its fresh entity; stop when it was closed or deleted meanwhile.
        if (AutoReadEnabled && _autoReadDay is { } readDay)
        {
            var fresh = days.FirstOrDefault(d => d.Id == readDay.Id);
            if (fresh is null || fresh.IsLocked)
                StopAutoRead();
            else
                _autoReadDay = fresh;
        }
        RaiseAutoReadDayNote();

        // Default the watched file to the current day's folder (day{N}/event.csv) unless the user
        // already typed a path. Done after the day is resolved so it follows the selected day.
        SyncDefaultFilePath();

        // Merge the fresh log into the existing rows (auto-read reloads on every new read): a row that is still
        // there keeps its object — and the selection, so the splits panel doesn't flicker shut — and repaints
        // only the cells that changed; a new read is inserted, a cleared one removed.
        RowSync.Sync(Readouts, rows,
            itemKey: row => row.Id,
            rowKey: row => row.Id,
            create: row => new FinishReadRowViewModel(row, Localization),
            update: (vm, row) => vm.Apply(row));
        if (SelectedReadout is { } selected)
        {
            // The selected row survived as the same object, so the selection setter did not re-run: refresh its
            // splits here, as they are judged from data that may have just changed.
            if (!Readouts.Contains(selected))
                SelectedReadout = null;
            else if (Splits.IsOpen)
                LoadSplitsFor(selected);
        }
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

    // Sets the default per-day readout path (day{N}/event.csv) when the field is blank or still points
    // at another day's default — so switching the day repoints the watch, but a custom path is kept.
    // The folder is this machine's (IEventFiles.LocalReadoutDirectory): the day folder locally, a local
    // per-host folder on a station — the reader is plugged into this computer in either role (П17).
    private void SyncDefaultFilePath()
    {
        var ev = _session.CurrentEvent;
        var day = _session.CurrentDay;
        // A running watch keeps its file even while the pages show another day.
        if (ev is null || day is null || AutoReadEnabled)
            return;

        var def = DefaultPathFor(ev, day.Number);
        if (string.IsNullOrWhiteSpace(AutoReadFilePath) || IsADayDefaultPath(ev))
            AutoReadFilePath = def;
    }

    private string DefaultPathFor(EventSummary ev, int dayNumber)
        => Path.Combine(_eventFiles.LocalReadoutDirectory(ev.FolderPath, ev.Identifier, dayNumber), DefaultReadoutFileName);

    // True when the current path is some day's default event.csv (so it may be repointed on day switch):
    // an event.csv in a day{N} folder (the local layout), or exactly the default of one of the competition's
    // days — a station's local day folder need not be named day{N}.
    private bool IsADayDefaultPath(EventSummary ev)
    {
        var name = Path.GetFileName(AutoReadFilePath);
        if (!string.Equals(name, DefaultReadoutFileName, StringComparison.OrdinalIgnoreCase))
            return false;
        var parent = Path.GetFileName(Path.GetDirectoryName(AutoReadFilePath) ?? string.Empty);
        if (parent.StartsWith("day", StringComparison.OrdinalIgnoreCase))
            return true;
        return DayOptions.Any(o => o.Day is { } d
            && string.Equals(AutoReadFilePath, DefaultPathFor(ev, d.Number), StringComparison.OrdinalIgnoreCase));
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

    /// <summary>Opens the splits panel for a log row (a double click on it).</summary>
    public void OpenSplits(FinishReadRowViewModel row)
    {
        Splits.IsOpen = true;
        if (ReferenceEquals(SelectedReadout, row))
            LoadSplitsFor(row);
        else
            SelectedReadout = row;
    }

    // While the splits panel is open, selecting a log row loads its discipline-specific splits into it; no selection
    // closes it. An unrecognised chip still shows its raw passage (every punch in chip order) — just
    // without a prescribed course to judge it against. The build is SQLite work, so it runs off the UI thread.
    partial void OnSelectedReadoutChanged(FinishReadRowViewModel? value)
    {
        if (value is null)
        {
            Splits.IsOpen = false;
            Splits.Clear();
        }
        else if (Splits.IsOpen)
        {
            LoadSplitsFor(value);
        }
    }

    // Builds the panel heading for a row and loads its splits (see OnSelectedReadoutChanged).
    private void LoadSplitsFor(FinishReadRowViewModel value)
    {
        var id = value.Id;

        // Header line: «#bib  ПІБ (group) · chip XXXXX» — bib and chip prefix the name/group so the
        // panel identifies the runner at a glance (parts are dropped when blank).
        var nameAndGroup = string.IsNullOrWhiteSpace(value.GroupName)
            ? value.FullName
            : $"{value.FullName} ({value.GroupName})";

        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(value.ParticipantNumber))
            parts.Add($"#{value.ParticipantNumber}");
        if (!string.IsNullOrWhiteSpace(nameAndGroup))
            parts.Add(nameAndGroup);
        if (!string.IsNullOrWhiteSpace(value.ChipNumber))
            parts.Add(string.Format(Localization.Get("FinishRead.Splits.ChipLabel"), value.ChipNumber));

        var heading = string.Join("  ·  ", parts);

        _ = LoadSplitsAsync(id, heading);
    }

    private async Task LoadSplitsAsync(Guid readoutId, string heading)
    {
        var view = await _busy.RunAsync(() => _editor.GetFinishSplitsAsync(readoutId));

        // The selection may have changed (or the panel been closed) while we awaited; only apply if still the chosen row.
        if (!Splits.IsOpen || SelectedReadout?.Id != readoutId)
            return;

        if (view is null)
            Splits.Clear();
        else
            Splits.Show(view, heading, SelectedReadout?.Neutral, SelectedReadout?.ClockOffsets);
    }


    // Prints the split printout for a log row (the print icon in the «Дії» column). Prints straight to the
    // configured printer; when none is set yet (or the saved one is gone), opens the print-settings modal
    // first and prints with the freshly chosen target. A no-op where there is no print system (neither
    // Windows nor CUPS): a localized message says so.
    [RelayCommand]
    private async Task PrintRowAsync(FinishReadRowViewModel? row)
    {
        if (row is null)
            return;

        if (!_printer.IsSupported)
        {
            await ShowInfoAsync("Print.Unsupported");
            return;
        }

        var settings = await _appSettings.GetPrintSettingsAsync();
        var installed = _printer.GetInstalledPrinters();
        // Force the settings modal when nothing is chosen or the saved printer is no longer installed.
        if (!settings.HasPrinter || !installed.Contains(settings.PrinterName))
        {
            var saved = await _dialogs.ShowPrintSettingsAsync(
                new PrintSettingsViewModel(Localization, _appSettings, _printer, settings));
            if (!saved)
                return;
            settings = await _appSettings.GetPrintSettingsAsync();
            if (!settings.HasPrinter)
                return;
        }

        try
        {
            // A slip printed from the log is a re-print: the place counts everyone read out so far.
            if (!await PrintReadoutAsync(row.Id, settings, reprint: true))
                return;
        }
        catch (PrintNotSupportedException)
        {
            await ShowInfoAsync("Print.Unsupported");
        }
    }

    // Builds and prints the split printout for one readout id to the given printer, logging on success.
    // Returns false when there was nothing to print (the row resolved to no document). Shared by the
    // manual «друк» action and the auto-print path; the caller owns any user-facing error handling.
    // reprint: the slip's place counts the read-outs logged after this one too (see GetSplitPrintDocumentAsync).
    private async Task<bool> PrintReadoutAsync(Guid readoutId, PrintSettings settings, bool reprint, Guid? dayId = null)
    {
        var doc = await _busy.RunAsync(() => _editor.GetSplitPrintDocumentAsync(readoutId, reprint, forDayId: dayId));
        if (doc is null)
            return false;

        await _printer.PrintAsync(doc, BuildPrintLabels(), settings);
        _log.Action(string.Format(Localization.Get("FinishRead.Print.Log"), doc.ChipNumber, settings.PrinterName));
        return true;
    }

    // Relay: a leg that finished before the previous one — exchanges the two runners' chips after a confirmation (one
    // undo step) and reloads, so both legs are judged anew.
    [RelayCommand]
    private async Task SwapLegChipsAsync(FinishReadRowViewModel? row)
    {
        if (row?.ChipSwap is not { } swap || !await EnsureDayEditableAsync())
            return;

        var confirmed = await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
            Localization, "FinishRead.SwapChips.Title", "FinishRead.SwapChips.Message", "FinishRead.SwapChips.Confirm")
        {
            IsDestructive = false,
            MessageArgs = [swap.Leg - 1, swap.PreviousFullName, swap.PreviousChip, swap.Leg, swap.FullName, swap.Chip]
        });
        if (!confirmed)
            return;

        var step = CaptureUndoAction(Localization.Get("FinishRead.SwapChips.Title"));
        await _busy.RunAsync(() => RunUndoAsync(step, () => _editor.SwapParticipantDayChipsAsync(
            swap.ParticipantId, swap.DayId, swap.PreviousChip, swap.Chip)));
        _log.Action(string.Format(Localization.Get("FinishRead.SwapChips.Log"), swap.Chip, swap.PreviousChip));
        await LoadAsync();
    }

    // Opens the edit modal for a log row (the pencil in the «Дії» column): reassign the chip to another
    // participant, edit the start/finish/punch times and codes, and set a manual status. On save it
    // persists the edit (and any reassignment) and reloads so the log + splits panel reflect the change.
    [RelayCommand]
    private async Task EditRowAsync(FinishReadRowViewModel? row)
    {
        if (row is null || !await EnsureDayEditableAsync())
            return;

        var data = await _busy.RunAsync(() => _editor.GetFinishReadoutEditAsync(row.Id));
        if (data is null)
            return;

        var edit = await _dialogs.ShowFinishReadoutEditAsync(new FinishReadoutEditViewModel(Localization, data));
        if (edit is null)
            return;

        await _busy.RunAsync(() => _editor.UpdateFinishReadoutAsync(edit));
        _log.Action(string.Format(Localization.Get("FinishRead.Edit.Log"), edit.ChipNumber));
        await LoadAsync();
    }

    // Opens the «проблемні КП» modal: tick the day's broken controls. On save it persists the disabled set
    // and reloads so the log statuses and splits recompute (a disabled control is no longer required, so a
    // runner who missed it is not penalised). A no-op when no day is selected.
    [RelayCommand]
    private async Task OpenProblematicControlsAsync()
    {
        if (_session.CurrentDay is null || !await EnsureDayEditableAsync())
            return;

        var controls = await _busy.RunAsync(() => _editor.GetControlPointsAsync());
        var items = controls
            .Select(cp => new ProblematicControlItem(cp.Id, ControlLabel(cp), cp.IsDisabled))
            .ToList();

        var disabledIds = await _dialogs.ShowProblematicControlsAsync(
            new ProblematicControlsViewModel(Localization, items));
        if (disabledIds is null)
            return;

        await _busy.RunAsync(() => _editor.SetProblematicControlsAsync(disabledIds));
        _log.Action(string.Format(Localization.Get("FinishRead.Problematic.Log"), disabledIds.Count));
        await LoadAsync();
    }

    // «Віднятий час на перегонах»: per group, the legs whose time the results leave out. Saves the changed groups and reloads,
    // so the log's results recompute.
    [RelayCommand]
    private async Task OpenNeutralLegsAsync()
    {
        if (_session.CurrentDay is null || !await EnsureDayEditableAsync())
            return;

        var groups = await _busy.RunAsync(() => _editor.GetNeutralLegsAsync());
        var changed = await _dialogs.ShowNeutralLegsAsync(new NeutralLegsViewModel(Localization, groups));
        if (changed is null || changed.Count == 0)
            return;

        await _busy.RunAsync(() => _editor.SetNeutralLegsAsync(changed));
        var names = groups.Where(g => changed.ContainsKey(g.GroupId)).Select(g => g.Name.Trim());
        _log.Action(string.Format(Localization.Get("NeutralLegs.Log"), string.Join(", ", names)));
        await LoadAsync();
    }

    // «Поправка часу станцій»: the start, the finish and every КП of the day. Saved as one undo step; the log's results
    // recompute from the shifted times.
    [RelayCommand]
    private async Task OpenClockOffsetsAsync()
    {
        if (_session.CurrentDay is not { } day || !await EnsureDayEditableAsync())
            return;

        var (offsets, points) = await _busy.RunAsync(async () =>
            (await _editor.GetClockOffsetsAsync(day.Id), await _editor.GetControlPointsAsync()));
        var changed = await _dialogs.ShowClockOffsetsAsync(new ClockOffsetsViewModel(Localization, offsets, points));
        if (changed is null || changed.Serialize() == offsets.Serialize())
            return;

        var step = CaptureUndoAction(Localization.Get("ClockOffsets.Undo"));
        await _busy.RunAsync(() => RunUndoAsync(step, () => _editor.SetClockOffsetsAsync(day.Id, changed)));
        _log.Action(string.Format(Localization.Get("ClockOffsets.Log"),
            changed.IsEmpty ? "—" : ClockOffsetTexts.Describe(changed.Entries, Localization)));
        await LoadAsync();
    }

    // The label shown for a control point in the «проблемні КП» modal: its code, plus a parenthetical type
    // hint for the start/finish markers (so they're recognisable — they don't normally count as КП).
    private string ControlLabel(BusinessLogic.Entities.ControlPoint cp)
    {
        var code = string.IsNullOrWhiteSpace(cp.Code) ? "—" : cp.Code.Trim();
        return cp.Type switch
        {
            OrientPyx.Plugins.Sdk.ControlPointType.Start => $"{code} ({Localization.Get("ControlPoints.Type.Start")})",
            OrientPyx.Plugins.Sdk.ControlPointType.Finish => $"{code} ({Localization.Get("ControlPoints.Type.Finish")})",
            _ => code
        };
    }

    // Opens the print-settings modal from the page header (printer + roll width), independent of a print.
    [RelayCommand]
    private async Task OpenPrintSettingsAsync()
    {
        var settings = await _appSettings.GetPrintSettingsAsync();
        await _dialogs.ShowPrintSettingsAsync(
            new PrintSettingsViewModel(Localization, _appSettings, _printer, settings));
    }

    // Localized captions the printer draws around the values (the document itself is values-only); shared with
    // the print-settings dialog's test slip.
    private SplitPrintLabels BuildPrintLabels() => SplitPrintLabelsFactory.Create(Localization);

    // A single-button (OK) message modal, reusing the confirm dialog for an info-only notice.
    private Task ShowInfoAsync(string messageKey) => _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
        Localization,
        titleKey: "Print.Settings.Title",
        messageKey: messageKey,
        confirmKey: "Common.Ok",
        cancelKey: "Common.Ok"));

    // --- Auto-read wiring

    /// <summary>«Джерело зчитки»: a file another program writes, or the USB SPORTident station (shared, per computer).</summary>
    public ReadoutSourceViewModel ReadoutSource { get; }

    /// <summary>The poll interval matters only when another program writes the file; the station kicks the poll itself.</summary>
    public bool ShowAutoReadInterval => !ReadoutSource.IsStationMode;

    // Switching file ⇄ station: the interval shows or hides, and a «no file yet» warning no longer applies to a
    // file the app creates itself.
    private void OnReadoutSourceModeChanged()
    {
        OnPropertyChanged(nameof(ShowAutoReadInterval));
        UpdateActivityStatus();
        if (AutoReadEnabled)
            _ = ValidateReadoutFileAsync();
    }

    partial void OnAutoReadEnabledChanged(bool value)
    {
        // A read-out IS a write to the day, so a closed day must not start one. The poller's own
        // DayLockedException backstop only reports the refusal after the fact (and only in the banner);
        // refusing here keeps the switch honest — it flips straight back and says why.
        if (value && IsDayLocked)
        {
            _ = RefuseAutoReadAsync();
            return;
        }

        if (value)
        {
            // Starting today's read-out is the moment an earlier day left open becomes dangerous, so
            // ask about those first; the watch only starts once that question is settled.
            _ = StartAutoReadCheckedAsync();
        }
        else
        {
            _poller.Stop();
            HideActivity();
            AutoReadError = string.Empty;
            ResetSeenInFile();
            _autoReadDay = null;
            _autoReadEvent = null;
            // Off: its start button is in the unfolded panel.
            IsAutoReadExpanded = true;
        }
        RaiseAutoReadDayNote();
        RaiseAutoReadSummary();
    }

    partial void OnAutoReadFilePathChanged(string value)
    {
        if (AutoReadEnabled && !IsAutoReadPaused)
            StartAutoRead();
        UpdateActivityStatus();
        RaiseAutoReadSummary();
    }

    partial void OnAutoReadIntervalSecondsChanged(int value)
    {
        if (AutoReadEnabled && !IsAutoReadPaused)
            StartAutoRead();
        UpdateActivityStatus();
    }

    // Puts the auto-read switch back to off and explains the closed day. Deferred to the next dispatcher
    // pass so the reset isn't swallowed by the property change that is still being raised.
    private async Task RefuseAutoReadAsync()
    {
        await Dispatcher.UIThread.InvokeAsync(() => AutoReadEnabled = false, DispatcherPriority.Background);
        await ExplainDayLockAsync();
    }

    // Warns about still-open earlier days before the first punch of this day is written, then starts the
    // watch. Cancelling the warning (as opposed to choosing to leave them open) aborts the start, so the
    // switch goes back to off.
    private async Task StartAutoReadCheckedAsync()
    {
        if (!await _dayLock.EnsurePreviousDaysClosedAsync())
        {
            await Dispatcher.UIThread.InvokeAsync(() => AutoReadEnabled = false, DispatcherPriority.Background);
            return;
        }

        // The user may have switched the day or turned the watch off again while the dialog was open.
        if (!AutoReadEnabled)
            return;

        // The watch reads into the day it is started on, whatever day the pages show later.
        _autoReadDay = _session.CurrentDay;
        _autoReadEvent = _session.CurrentEvent?.FolderPath;
        RaiseAutoReadDayNote();
        LastReadAt = null;
        _missingStartsSkipped = false;
        StartAutoRead();
        ShowActivity();
        // It runs: the settings fold into one status line, the log takes their room.
        IsAutoReadExpanded = false;
    }

    [RelayCommand]
    private void IncrementInterval() => AutoReadIntervalSeconds++;

    [RelayCommand]
    private void DecrementInterval()
    {
        if (AutoReadIntervalSeconds > 1)
            AutoReadIntervalSeconds--;
    }

    private void StartAutoRead()
    {
        if (string.IsNullOrWhiteSpace(AutoReadFilePath))
        {
            _poller.Stop();
            return;
        }

        // Validate the file up front so the operator gets an immediate, specific message instead of a
        // silent no-op: a missing file usually means the timing software isn't exporting here (or the
        // wrong list format is selected), and an existing file the current parser can't read is the
        // wrong format. The poller creates the file when absent, so this check runs BEFORE it starts.
        _ = ValidateReadoutFileAsync();

        // A fresh watch (new file, new interval, re-enabled) re-primes: whatever is in the file at its
        // first tick counts as history, not as repeat reads to print.
        ResetSeenInFile();

        var interval = TimeSpan.FromSeconds(Math.Max(1, AutoReadIntervalSeconds));
        _poller.Start(AutoReadFilePath, interval, OnPolledContentAsync, NewFileHeaderAsync);
    }

    // The header a brand-new read-out file is seeded with (ReaderUI appends to an existing file without one).
    private async Task<string?> NewFileHeaderAsync() => (await _readoutParsers.GetCurrentAsync()).NewFileHeader;

    // Sets AutoReadError to a specific message when the watched file is missing or the current timing
    // system's parser can't read it, or clears it when the file looks right (or can't be examined yet).
    // Never throws. The "wrong format" message is per readout type (SPORTident points at the Config+ list
    // format; Sport Time is a generic mismatch).
    private async Task ValidateReadoutFileAsync()
    {
        var path = AutoReadFilePath;
        if (string.IsNullOrWhiteSpace(path))
        {
            AutoReadError = string.Empty;
            return;
        }

        try
        {
            if (!File.Exists(path))
            {
                // Reading from the station: the app creates the file with the first card — nothing to warn about.
                if (ReadoutSource.IsStationMode)
                {
                    AutoReadError = string.Empty;
                    return;
                }
                // No file at all — the timing software isn't exporting here. Point at the readout setup.
                AutoReadError = Localization.Get(NoFileErrorKey());
                return;
            }

            var bytes = await File.ReadAllBytesAsync(path);
            var content = CsvEncodingReader.Decode(bytes);
            var parser = await _readoutParsers.GetCurrentAsync();
            // An empty file is the correct start state (the reader hasn't written yet) — not an error.
            if (!string.IsNullOrWhiteSpace(content) && !parser.CanParse(content))
            {
                AutoReadError = Localization.Get("FinishRead.AutoRead.Error.WrongFormat");
                return;
            }

            AutoReadError = string.Empty;
        }
        catch
        {
            // Locked/unreadable right now — don't nag; the poll loop will read it when it can.
            AutoReadError = string.Empty;
        }
    }

    // The "no file" message keyed on the selected timing system: SPORTident nudges the operator toward the
    // Config+ list format; Sport Time gives a generic "not exporting here" note.
    private string NoFileErrorKey() =>
        _readoutType == ReadoutType.SportTime
            ? "FinishRead.AutoRead.Error.NoFileSportTime"
            : "FinishRead.AutoRead.Error.NoFile";

    // Runs on a pool thread (the poller's loop). Parse + import are synchronous SQLite work, so they
    // stay off the UI thread; only the reload hops back. Silent: it just appends new reads.
    private async Task OnPolledContentAsync(string content)
    {
        if (string.IsNullOrWhiteSpace(content) || _autoReadDay is not { } readDay)
            return;

        try
        {
            var parser = await _readoutParsers.GetCurrentAsync();

            // The file has content but this parser can't read it. That's almost always the wrong timing
            // system selected in Settings (or the wrong list format exported) — NOT a half-written file,
            // because CanParse keys on the header row, which is written whole and first. Surface it as a
            // banner instead of silently skipping every tick, so the operator learns why nothing appears.
            if (!parser.CanParse(content))
            {
                await Dispatcher.UIThread.InvokeAsync(() =>
                    AutoReadError = Localization.Get("FinishRead.AutoRead.Error.WrongFormat"));
                return;
            }

            var data = parser.Parse(content);
            // A good parse means the file is in the right format — clear any earlier warning banner.
            if (HasAutoReadError)
                await Dispatcher.UIThread.InvokeAsync(() => AutoReadError = string.Empty);

            var result = await _editor.ImportFinishReadoutsAsync(data, forDayId: readDay.Id);
            MarkAddedSeenInFile(result.AddedReads ?? []);
            if (result.Added > 0)
            {
                await HandleNewReadsAsync(result.AddedIds);
                await Dispatcher.UIThread.InvokeAsync(LoadAsync);
            }

            await HandleRepeatedReadsAsync(result.Duplicates);
        }
        catch (ReadoutFormatException)
        {
            // Passed CanParse but still failed mid-parse — likely a half-written row; skip this tick.
        }
        catch (DayLockedException ex)
        {
            // The day was closed for editing (a read-out IS a write to it). Say so in the banner rather
            // than failing silently — the operator is standing at the finish and needs to know why the
            // chip didn't register. Reopening the day with the lock resumes reading immediately.
            var message = string.Format(Localization.Get("FinishRead.AutoRead.Error.DayLocked"), ex.DayNumber);
            await Dispatcher.UIThread.InvokeAsync(() => AutoReadError = message);
        }
    }

    // Splits the freshly-logged reads into those that resolved to a day member and those that did not.
    // Recognised reads follow the plain auto-print path (print silently when auto-print is on). An
    // UNRECOGNISED read never auto-prints on its own: instead it pops the assignment modal (the same
    // modal the «edit» pencil opens, titled for the unknown-chip case) so the operator can find and
    // assign the participant — even while they're on another page. Then, only when auto-print is on:
    //   • Save   → the chip is now assigned; print the printout for that participant.
    //   • Cancel → print the printout for the unknown read as-is.
    // The modals run beside the poll (EnqueueUnknownRead), one at a time: while one is open the next finishers are
    // still logged and printed. Runs on the poller's thread.
    private async Task HandleNewReadsAsync(IReadOnlyList<Guid> readoutIds)
    {
        if (readoutIds.Count == 0)
            return;
        var now = DateTime.Now;
        Dispatcher.UIThread.Post(() => LastReadAt = now);

        // Classify each new id as known / unknown from the freshly-computed rows (of the watch's day).
        var rows = await _editor.GetFinishReadoutRowsAsync(forDayId: AutoReadDayId);
        var byId = rows.ToDictionary(r => r.Id);

        foreach (var id in readoutIds)
        {
            if (byId.TryGetValue(id, out var row) && !row.IsKnown)
            {
                // The beeps go off the moment the chip is read; its dialog waits for the earlier ones, the reading doesn't.
                AlertUnknownChip(row);
                EnqueueUnknownRead(id);
            }
            else
            {
                // A rental chip due back: tell the judge before the slip prints (printing may take a moment).
                NotifyCollectChip(row);
                var needsStart = row is not null && NeedsStart(row);
                // The beeps go off at every such read: «Більше не питати» stops the window only.
                if (needsStart)
                    AlertMissingStart(row!);
                // No start time: ask for it now, while the runner stands here; the slip prints with the answer.
                if (needsStart && !_missingStartsSkipped)
                    EnqueueUnknownRead(id, missingStart: true);
                else
                    await AutoPrintNewReadsAsync([id]);
            }
        }
    }

    // A runner who reads out a second time with an identical passage produces a record that is already
    // logged, so nothing is written (the log must not double). When auto-print is on we still hand them a
    // second slip — the usual reason for the repeat read is a lost or misprinted printout.
    //
    // The watched file is re-read whole on every tick, so being a duplicate is not enough — the row the
    // runner read an hour ago comes back on every single tick. What marks a REAL repeat read is the read
    // mark ("Read on" / "read at"), stamped anew each time a chip touches the station: the same row
    // re-read all afternoon keeps one key and prints once, while a second physical read-out arrives with
    // a new mark and gets its slip. The first tick of a watch only primes the set (printing nothing), so
    // the log's existing rows don't all print at once.
    // Runs on the poller's thread; never throws out of the poll.
    private async Task HandleRepeatedReadsAsync(IReadOnlyList<FinishReadoutDuplicate> duplicates)
    {
        // Occurrence-numbered so two read-outs that landed on the SAME mark (a format with no read-mark
        // column at all, or one whose resolution is a whole second) still count as two.
        var keys = new List<(FinishReadoutDuplicate Duplicate, string Key)>(duplicates.Count);
        var occurrence = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var duplicate in duplicates)
        {
            var baseKey = duplicate.ContentKey + Separator + duplicate.ReadMark;
            var n = occurrence.TryGetValue(baseKey, out var seen) ? seen + 1 : 1;
            occurrence[baseKey] = n;
            keys.Add((duplicate, $"{baseKey}{Separator}{n}"));
        }

        if (!_fileSeenPrimed)
        {
            // First tick of this watch: everything already in the file is history, not a repeat read.
            foreach (var (_, key) in keys)
                _seenInFile.Add(key);
            _fileSeenPrimed = true;
            return;
        }

        var repeats = keys.Where(k => _seenInFile.Add(k.Key)).Select(k => k.Duplicate).ToList();
        if (repeats.Count == 0)
            return;

        // Chip numbers for the log line come from the store, not the bound collection — this runs on the
        // poller's thread and Readouts belongs to the UI.
        var rows = await _editor.GetFinishReadoutRowsAsync(forDayId: AutoReadDayId);
        var byId = rows.ToDictionary(r => r.Id);
        foreach (var repeat in repeats)
        {
            var chip = byId.TryGetValue(repeat.ReadoutId, out var row) ? row.ChipNumber : string.Empty;
            _log.Action(string.Format(Localization.Get("FinishRead.Repeat.Log"), chip));
            // The runner is back at the station with the chip in hand — it still has to be taken.
            NotifyCollectChip(row);
            // A second slip: its place counts everyone read out since the first one.
            await AutoPrintNewReadsAsync([repeat.ReadoutId], reprint: true);
        }
    }

    // A row logged this tick is still in the file, so from the next tick on it comes back as a duplicate of
    // itself. Without this it would miss _seenInFile and be taken for a repeat read — printing its slip a
    // second time. It is always occurrence 1: had its (key, mark) been logged before, it'd be a duplicate now.
    private void MarkAddedSeenInFile(IReadOnlyList<FinishReadoutDuplicate> added)
    {
        foreach (var read in added)
            _seenInFile.Add($"{read.ContentKey}{Separator}{read.ReadMark}{Separator}1");
    }

    // An unknown read waiting for its dialog, with the competition and day it was read into (the pages may move on).
    private sealed record UnknownRead(Guid ReadoutId, Guid DayId, string? Event, bool MissingStart = false);

    // «Пропустити всі» on a missing start: a day without a start protocol must not ask at every finisher. Until the next
    // time the auto-read is switched on.
    private volatile bool _missingStartsSkipped;

    // Read out with no start from anywhere (DNS), though the runner did finish: the judge is asked for the start at once. A
    // later relay leg starts at the handover, so it has nothing to type.
    private static bool NeedsStart(FinishReadoutRow row) =>
        row is { IsKnown: true, IsManualStatus: false, Status: FinishStatus.Dns, ResolvedStartTime: null, RelayLeg: null or 1 }
        && row.FinishTime is not null;

    private readonly Queue<UnknownRead> _unknownReads = new();
    private bool _unknownPumpRunning;

    // Queues an unknown read for its assignment dialog and returns at once, so the poll never waits for the judge.
    private void EnqueueUnknownRead(Guid readoutId, bool missingStart = false)
    {
        if (AutoReadDayId is not { } dayId)
            return;
        lock (_unknownReads)
        {
            _unknownReads.Enqueue(new UnknownRead(readoutId, dayId, _autoReadEvent, missingStart));
            if (_unknownPumpRunning)
                return;
            _unknownPumpRunning = true;
        }
        Task.Run(PumpUnknownReadsAsync).Forget();
    }

    // Shows the waiting dialogs one after another. «Cancel for all» leaves every read waiting at that moment unknown.
    private async Task PumpUnknownReadsAsync()
    {
        while (true)
        {
            UnknownRead read;
            lock (_unknownReads)
            {
                if (_unknownReads.Count == 0)
                {
                    _unknownPumpRunning = false;
                    return;
                }
                read = _unknownReads.Dequeue();
            }

            try
            {
                if (!await PromptUnknownReadAsync(read))
                    continue;
                List<UnknownRead> rest;
                lock (_unknownReads)
                {
                    // Only the same question is skipped; the others keep waiting.
                    rest = _unknownReads.Where(r => r.MissingStart == read.MissingStart).ToList();
                    var others = _unknownReads.Where(r => r.MissingStart != read.MissingStart).ToList();
                    _unknownReads.Clear();
                    others.ForEach(_unknownReads.Enqueue);
                }
                if (read.MissingStart)
                    _missingStartsSkipped = true;
                foreach (var skipped in rest)
                    await LeaveUnknownAsync(skipped);
            }
            catch (DayLockedException ex)
            {
                var message = string.Format(Localization.Get("FinishRead.AutoRead.Error.DayLocked"), ex.DayNumber);
                await Dispatcher.UIThread.InvokeAsync(() => AutoReadError = message);
            }
            catch (Exception ex)
            {
                // One failed dialog must not leave the later ones waiting for ever.
                Task.FromException(ex).Forget();
            }
        }
    }

    // The read's row while it still is an unknown chip of the open competition; null once it was assigned or deleted
    // from the log meanwhile, or another competition was opened.
    private async Task<FinishReadoutRow?> StillUnknownAsync(UnknownRead read)
    {
        if (read.Event is null || _session.CurrentEvent?.FolderPath != read.Event)
            return null;
        var rows = await _editor.GetFinishReadoutRowsAsync(forDayId: read.DayId);
        return rows.FirstOrDefault(r => r.Id == read.ReadoutId && (read.MissingStart ? NeedsStart(r) : !r.IsKnown));
    }

    private async Task LeaveUnknownAsync(UnknownRead read)
    {
        if (await StillUnknownAsync(read) is not { } row)
            return;
        _log.Action(string.Format(
            Localization.Get(read.MissingStart ? "FinishRead.MissingStart.LeftLog" : "FinishRead.Unknown.LeftLog"),
            read.MissingStart ? row.FullName : row.ChipNumber));
        await AutoPrintNewReadsAsync([read.ReadoutId], dayId: read.DayId);
    }

    // Opens the unknown-chip assignment modal for one read on the UI thread and prints per its outcome.
    // The modal is the edit modal reused with an unknown-chip title. Reassignment is persisted by
    // UpdateFinishReadoutAsync (via the edit result). Printing is gated on auto-print being on; a Save
    // prints the (now-assigned) read, a Cancel prints the still-unknown read.
    // Returns true when the operator chose "cancel for all" so the reads still waiting are left unknown.
    private async Task<bool> PromptUnknownReadAsync(UnknownRead read)
    {
        if (await StillUnknownAsync(read) is null)
            return false;
        var data = await _editor.GetFinishReadoutEditAsync(read.ReadoutId, forDayId: read.DayId);
        if (data is null)
            return false;

        var vm = new FinishReadoutEditViewModel(
            Localization, data,
            titleKey: read.MissingStart ? "FinishRead.MissingStart.Title" : "FinishRead.Unknown.Title",
            showCancelAll: true, missingStart: read.MissingStart);
        var edit = await Dispatcher.UIThread.InvokeAsync(() =>
            _dialogs.ShowFinishReadoutEditAsync(vm));

        if (edit is null)
        {
            // Cancel (or cancel-for-all): leave the read unknown; if auto-print is on, print it as-is.
            await LeaveUnknownAsync(read);
            return vm.CancelledAll;
        }
        if (_session.CurrentEvent?.FolderPath != read.Event)
            return false;

        // Save: persist the edit + reassignment (creating the participant first when the operator
        // filled in the new-participant form), then (if auto-print on) print for the assigned runner.
        await _editor.UpdateFinishReadoutAsync(edit, forDayId: read.DayId);
        _log.Action(edit.NewParticipant is { } created
            ? string.Format(Localization.Get("FinishRead.Unknown.CreatedLog"), created.FullName, edit.ChipNumber)
            : string.Format(Localization.Get(read.MissingStart ? "FinishRead.Edit.Log" : "FinishRead.Unknown.AssignedLog"), edit.ChipNumber));
        await Dispatcher.UIThread.InvokeAsync(LoadAsync);
        // With a holder now, the chip may turn out to be a rental one due back.
        if (CollectChipAlertsOn && !read.MissingStart)
            NotifyCollectChip((await _editor.GetFinishReadoutRowsAsync(forDayId: read.DayId)).FirstOrDefault(r => r.Id == read.ReadoutId));
        await AutoPrintNewReadsAsync([read.ReadoutId], dayId: read.DayId);
        return false;
    }

    // Silently prints each newly-read row when auto-print is on and a printer is configured. No-op when the
    // toggle is off, no printer is set (or it's gone), or printing isn't supported on this build — auto-read
    // must never block on a dialog or throw out of the poll loop. Runs on the poller's thread, and for an unknown read's
    // slip on its dialog's (dayId = the day it was read into).
    // reprint: a repeat read's second slip, whose place counts the later read-outs too.
    private async Task AutoPrintNewReadsAsync(IReadOnlyList<Guid> readoutIds, bool reprint = false, Guid? dayId = null)
    {
        if (!AutoPrintEnabled || readoutIds.Count == 0 || !_printer.IsSupported)
            return;

        var settings = await _appSettings.GetPrintSettingsAsync();
        if (!settings.HasPrinter || !_printer.GetInstalledPrinters().Contains(settings.PrinterName))
            return;

        foreach (var id in readoutIds)
        {
            try
            {
                await PrintReadoutAsync(id, settings, reprint, dayId ?? AutoReadDayId);
            }
            catch (PrintNotSupportedException)
            {
                return;
            }
        }
    }

    // Used on a competition switch / the watch's day closed: turning the toggle off runs OnAutoReadEnabledChanged → Stop.
    private void StopAutoRead() => AutoReadEnabled = false;

    // The day and competition the running watch writes to (set when it starts, cleared when it stops).
    private EventDay? _autoReadDay;
    private string? _autoReadEvent;

    private Guid? AutoReadDayId => _autoReadDay?.Id;

    /// <summary>Under the auto-read panel while the pages show another day than the one being read into.</summary>
    public string AutoReadOtherDayNote => AutoReadEnabled && _autoReadDay is { } d && d.Id != _session.CurrentDay?.Id
        ? string.Format(Localization.Get("FinishRead.AutoRead.OtherDay"), d.Number)
        : string.Empty;

    public bool HasAutoReadOtherDayNote => AutoReadOtherDayNote.Length > 0;

    /// <summary>The auto-read fields: dead on a closed day, except to stop a watch that reads into another day.</summary>
    public bool IsAutoReadPanelEnabled => !IsDayLocked || AutoReadEnabled;

    private void RaiseAutoReadDayNote()
    {
        OnPropertyChanged(nameof(AutoReadOtherDayNote));
        OnPropertyChanged(nameof(HasAutoReadOtherDayNote));
        OnPropertyChanged(nameof(IsAutoReadPanelEnabled));
        UpdateActivityStatus();
    }

    // Drops what this watch has seen in the file, so the next tick primes afresh instead of treating the
    // file's existing rows as repeat reads to print.
    private void ResetSeenInFile()
    {
        _seenInFile.Clear();
        _fileSeenPrimed = false;
    }

    // --- Top-bar background activity

    private void ShowActivity()
    {
        IsAutoReadPaused = false;
        _activity = new FinishReadActivity(
            Localization,
            pause: PauseAutoRead,
            resume: ResumeAutoRead,
            stop: StopAutoRead,
            openSettings: () => NavigateToSelfRequested?.Invoke(this, EventArgs.Empty));
        UpdateActivityStatus();
        _activities.Register(_activity);
    }

    private void HideActivity()
    {
        IsAutoReadPaused = false;
        if (_activity is null)
            return;
        _activities.Unregister(_activity);
        _activity = null;
    }

    private void PauseAutoRead()
    {
        if (!AutoReadEnabled || IsAutoReadPaused)
            return;
        _poller.Stop();
        IsAutoReadPaused = true;
        UpdateActivityStatus();
    }

    private void ResumeAutoRead()
    {
        if (!AutoReadEnabled || !IsAutoReadPaused)
            return;
        IsAutoReadPaused = false;
        StartAutoRead();
        UpdateActivityStatus();
    }

    private void UpdateActivityStatus()
    {
        if (_activity is null)
            return;

        var fileName = string.IsNullOrWhiteSpace(AutoReadFilePath) ? "—" : Path.GetFileName(AutoReadFilePath);
        var status = ReadoutSource.IsStationMode
            ? string.Format(Localization.Get(IsAutoReadPaused ? "Activity.FinishRead.StatusStationPaused" : "Activity.FinishRead.StatusStation"),
                fileName, ReadoutSource.PortShortName)
            : string.Format(Localization.Get(IsAutoReadPaused ? "Activity.FinishRead.StatusPaused" : "Activity.FinishRead.Status"),
                fileName, AutoReadIntervalSeconds);
        // Reading into another day than the pages show: name it; the head count below is the shown day's, so leave it out.
        if (_autoReadDay is { } readDay && readDay.Id != _session.CurrentDay?.Id)
        {
            _activity.StatusText = status + Environment.NewLine + string.Format(Localization.Get("Activity.FinishRead.Day"), readDay.Number);
            return;
        }
        // The head count on a second line, so the top-bar block answers «скільки ще в лісі» from any page.
        _activity.StatusText = _session.CurrentDay is null ? status : status + Environment.NewLine + CountsText(" · ");
    }

    // The status-bar head count («Зчиталося: N • На дистанції: M», plus unknown chips when there are any); blank
    // without a day.
    private void RefreshCounts() =>
        StatusInfo = _session.CurrentDay is null ? string.Empty : CountsText("    •    ");

    private string CountsText(string separator)
    {
        var parts = new List<string>(3)
        {
            string.Format(Localization.Get("FinishRead.Counts.ReadOut"), _counts.ReadOut),
            string.Format(Localization.Get("FinishRead.Counts.OnCourse"), _counts.OnCourse),
        };
        if (_counts.Unknown > 0)
            parts.Add(string.Format(Localization.Get("FinishRead.Counts.Unknown"), _counts.Unknown));
        return string.Join(separator, parts);
    }

    // --- Finish alerts: «Заберіть прокатний чіп», unknown chip, no start time

    private bool CollectChipAlertsOn => _preferences.CollectChipToast || _preferences.CollectChipSound
                                        || _preferences.CollectChipSystemNotification;

    // An unknown chip: three beeps, and while the window is not in front a Windows notification (its click brings the
    // window with the dialog forward) and the taskbar flash — each per the alert settings.
    private void AlertUnknownChip(FinishReadoutRow row)
    {
        if (_preferences.UnknownChipSound)
            _alerts.Play(FinishAlert.UnknownChip);
        if (_preferences.UnknownChipSystemNotification)
        {
            var (title, message) = FinishAlertTexts.UnknownChip(Localization, row.ChipNumber);
            _alerts.ShowNotification(FinishAlert.UnknownChip, title, message);
        }
        if (_preferences.FlashWhenInactive)
            _alerts.RequestAttention();
    }

    // A runner read out with no start time: the signals of an unknown chip (the same thing to do — come to the computer),
    // with switches of their own.
    private void AlertMissingStart(FinishReadoutRow row)
    {
        if (_preferences.MissingStartSound)
            _alerts.Play(FinishAlert.UnknownChip);
        if (_preferences.MissingStartSystemNotification)
        {
            var (title, message) = FinishAlertTexts.MissingStart(
                Localization, row.ParticipantNumber, row.FullName, row.GroupName);
            _alerts.ShowNotification(FinishAlert.UnknownChip, title, message);
        }
        if (_preferences.FlashWhenInactive)
            _alerts.RequestAttention();
    }

    // A fresh read of a rental chip due back (the holder's last day with it): the toast over whatever page is open
    // (it blocks nothing and closes by itself), the «дзінь-дон», and while the window is not in front a Windows
    // notification and the taskbar flash — each as the alert settings say. Called from the poller's thread — the toast and alert services marshal what needs the UI thread.
    private void NotifyCollectChip(FinishReadoutRow? row)
    {
        if (row is null || !CollectChipAlertsOn || !row.IsKnown || !row.CollectRentalChip)
            return;

        var (title, message) = FinishAlertTexts.CollectChip(
            Localization, row.ChipNumber, row.ParticipantNumber, row.FullName, row.GroupName);

        if (_preferences.CollectChipSound)
            _alerts.Play(FinishAlert.CollectChip);
        if (_preferences.CollectChipSystemNotification)
            _alerts.ShowNotification(FinishAlert.CollectChip, title, message);
        if (_preferences.FlashWhenInactive)
            _alerts.RequestAttention();
        if (_preferences.CollectChipToast)
            _toasts.Show(title, message);
    }
}
