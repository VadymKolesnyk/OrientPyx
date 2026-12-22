using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.ViewModels.Shared;
using OrientPyx.BusinessLogic.Services.Undo;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// «Результати на монітор» — generates self-contained, auto-refreshing / auto-scrolling HTML result screens
/// for venue monitors. The user defines a set of output files, each mapping a chosen subset of the active
/// day's groups to one .html file with its own column layout and timing. A background loop regenerates every
/// enabled file each tick from the day's computed results (the same data the protocols / online publish use),
/// surfaced in the top-bar block like the online publish. Settings are per-competition (event.db); the day
/// generated is the active session day.
/// </summary>
public sealed partial class MonitorResultsViewModel : PageViewModelBase
{
    private const int MaxLogLines = 200;
    // How often the loop checks whether any file is due to be rewritten — short, so a file is rewritten on its own
    // interval (a few seconds); the day's results are computed only when some file is due.
    private const int TickSeconds = 1;

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IMonitorHtmlWriter _writer;
    private readonly IBackgroundActivityService _activities;
    private readonly IBusyService _busy;
    private readonly IActivityLog _log;

    private CancellationTokenSource? _runCts;
    private Task? _runTask;
    private OutputActivity? _activity;

    public MonitorResultsViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IMonitorHtmlWriter writer,
        IBackgroundActivityService activities,
        IBusyService busy,
        IActivityLog log,
        IDataChangeBus bus,
        IWorkspaceMode mode)
        : base(localization)
    {
        _editor = editor;
        _session = session;
        _writer = writer;
        _activities = activities;
        _busy = busy;
        _log = log;
        // Live data: everything the results depend on — see ReloadAsync.
        ObserveData(bus, session, mode,
            DataArea.Participants, DataArea.ParticipantDays, DataArea.Readouts, DataArea.Groups, DataArea.GroupDaySettings,
            DataArea.ControlPoints, DataArea.CourseVariants, DataArea.Relay, DataArea.Days, DataArea.Settings,
            DataArea.CustomFields, DataArea.Competition, DataArea.AppData);

        // One shared column layout for ALL files (order + visibility). Editing it marks the settings dirty and
        // re-renders the selected file's preview; the reorder-by-drag on any preview header also moves it here.
        Columns = new ResultColumnsEditorViewModel(localization);
        Columns.Changed += (_, _) =>
        {
            if (SelectedFile is { } f)
                RequestPreviewRefresh(f);
            ScheduleAutoSave();
        };

        // Singleton VM: on a session change drop the cached preview snapshot (it's per-day) and reload. Generation
        // belongs to the competition and day it was started on (_runDay): another competition stops it, another day
        // on the pages (or saving «Інформація», a station's edit…) does not.
        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            if (IsGenerating && !string.Equals(_runEvent, _session.CurrentEvent?.FolderPath, StringComparison.Ordinal))
                StopGenerating();
            _previewSource = null;
            LoadAsync().Forget();
        });
    }

    /// <summary>The column layout shared by every output file (order + show/hide). Editing here or dragging a
    /// preview header changes what all rezNN pages show.</summary>
    public ResultColumnsEditorViewModel Columns { get; }

    public override string NavKey => "Nav.Monitor";
    public override string TitleKey => "Page.Monitor.Title";
    public override string TextKey => "Page.Monitor.Text";
    public override string HelpKeyPrefix => "Help.Monitor";

    /// <summary>Raised when "go to settings" is clicked on the top-bar activity — asks the shell to show this page.</summary>
    public event EventHandler? NavigateToSelfRequested;

    /// <summary>The configured output files.</summary>
    public ObservableCollection<MonitorFileViewModel> Files { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelectedFile))]
    private MonitorFileViewModel? _selectedFile;

    public bool HasSelectedFile => SelectedFile is not null;

    /// <summary>The active day's group names, offered to each file as toggles.</summary>
    public ObservableCollection<string> AvailableGroups { get; } = [];

    /// <summary>Selectable days for the top-right day picker.</summary>
    public ObservableCollection<DayOption> DayOptions { get; } = [];

    [ObservableProperty]
    private DayOption? _selectedDay;

    /// <summary>Day picker is shown only when the competition has more than one day.</summary>
    public bool ShowDaySelector => DayOptions.Count > 1;

    // True while LoadAsync syncs SelectedDay to the session, so the setter does NOT call
    // SetCurrentDayAsync (which would re-raise SessionChanged → LoadAsync in a loop).
    private bool _syncingDay;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStopped))]
    private bool _isGenerating;

    [ObservableProperty]
    private bool _isPaused;

    public bool IsStopped => !IsGenerating;

    /// <summary>True when no day is selected — generation needs the active session day.</summary>
    [ObservableProperty]
    private bool _hasDay;

    public ObservableCollection<string> LogLines { get; } = [];
    public string LogText => string.Join(Environment.NewLine, LogLines);

    /// <inheritdoc />
    /// <remarks>
    /// Drops the cached day snapshot and re-renders the selected file's preview; the file settings on screen are
    /// left alone (they auto-save, and a reload mid-edit would overwrite the pending value). The generator, when
    /// running, picks the new data up on its own tick.
    /// </remarks>
    protected override Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        _previewSource = null;
        if (SelectedFile is { } file)
            RequestPreviewRefresh(file, immediate: true);
        return Task.CompletedTask;
    }

    public async Task LoadAsync()
    {
        if (_session.CurrentEvent is null)
            return;

        // Opening the page reads the day afresh: a change made on another page of this app (a group's discipline,
        // a result) is this machine's own write, which the change bus does not replay here (see ObserveData).
        _previewSource = null;

        var (settings, days, groups, rankings) = await _busy.RunAsync(async () =>
        {
            var s = await _editor.GetMonitorSettingsAsync();
            var d = await _editor.GetDaysAsync();
            var g = _session.CurrentDay is null
                ? (IReadOnlyList<GroupDayRow>)[]
                : await _editor.GetGroupDayRowsAsync();
            // The additional rankings of a rogaine day («Абсолют») are tables like the groups'.
            var r = (await _editor.GetTeamRankingsAsync()).Rankings.Where(x => x is { IsAdditional: true, IsCombined: true }).ToList();
            return (s, d, g, r);
        });

        HasDay = _session.CurrentDay is not null;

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

        _loading = true; // populating groups / columns / files must not trigger auto-save
        try
        {
            AvailableGroups.Clear();
            foreach (var g in groups) // the day's order («Змінити порядок груп»)
                AvailableGroups.Add(g.Name);
            foreach (var r in rankings)
                AvailableGroups.Add(r.Name);

            // The shared column layout for all files (seeded from the first legacy per-file layout for old configs).
            Columns.Load((settings ?? MonitorSettings.Empty).EffectiveColumns);

            Files.Clear();
            foreach (var f in settings?.Files ?? [])
                Files.Add(CreateFileVm(f));

            SelectedFile = Files.FirstOrDefault();
        }
        finally
        {
            _loading = false;
        }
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
    // page (and stops generation); the _syncingDay guard stops LoadAsync's reassignment from re-entering.
    partial void OnSelectedDayChanged(DayOption? value)
    {
        if (_syncingDay || value?.Day is null)
            return;
        if (_session.CurrentDay?.Number == value.Number)
            return;

        _busy.RunAsync(() => _session.SetCurrentDayAsync(value.Day)).Forget();
    }

    private MonitorFileViewModel CreateFileVm(MonitorFile file)
    {
        var vm = new MonitorFileViewModel(Localization, file, AvailableGroups, Columns);
        vm.Changed += (_, _) => ScheduleAutoSave();
        // A group toggle on this file re-renders its live preview (only when it's the one on screen — the
        // others rebuild when next selected). Column changes are shared and handled on the Columns editor.
        vm.PreviewRefreshRequested += (s, e) =>
        {
            if (ReferenceEquals(s, SelectedFile))
                RequestPreviewRefresh((MonitorFileViewModel)s!);
        };
        return vm;
    }

    // The day's computed result snapshot the preview builds from, loaded ONCE per day and cached here so a
    // column/group toggle re-renders the preview without a DB read. Invalidated (cleared) on a day/session change.
    private MonitorPreviewSource? _previewSource;
    private Guid _previewSourceDay;

    // Debounce: a burst of toggles (e.g. «Позначити всі», or fast clicking) coalesces into ONE preview rebuild
    // once the user pauses, instead of rebuilding the (large) preview grid on every single change — that
    // per-change rebuild on the UI thread was the lag. Each request restarts the timer; the pending build is
    // also cancelled if it's superseded.
    private const int PreviewDebounceMs = 180;
    private CancellationTokenSource? _previewDebounceCts;

    // Re-render the preview for the selected file, debounced. The snapshot load is the only DB hit (off the UI
    // thread, once per day); the document build runs off-thread; only the final visual apply is on the UI thread.
    partial void OnSelectedFileChanged(MonitorFileViewModel? value)
    {
        // Switching files should feel immediate — no debounce delay, just refresh.
        if (value is not null)
            RequestPreviewRefresh(value, immediate: true);
    }

    private void RequestPreviewRefresh(MonitorFileViewModel file, bool immediate = false)
    {
        _previewDebounceCts?.Cancel();
        var cts = new CancellationTokenSource();
        _previewDebounceCts = cts;
        _ = RefreshPreviewAsync(file, immediate ? 0 : PreviewDebounceMs, cts.Token);
    }

    private async Task RefreshPreviewAsync(MonitorFileViewModel file, int delayMs, CancellationToken ct)
    {
        try
        {
            if (delayMs > 0)
                await Task.Delay(delayMs, ct); // collapse a burst of edits into one rebuild

            if (_session.CurrentEvent is null || _session.CurrentDay is not { } day)
            {
                file.ApplyPreview(null);
                return;
            }

            // Load + cache the day's snapshot the first time (or after a day change), off the UI thread.
            if (_previewSource is null || _previewSourceDay != day.Id)
            {
                var source = await Task.Run(() => _editor.GetMonitorPreviewSourceAsync(day.Id), ct);
                ct.ThrowIfCancellationRequested();
                _previewSource = source;
                _previewSourceDay = day.Id;
                // The day's extra columns (plugin / fields, §10.2) join the column picker; the ones the day cannot
                // fill («Наростаючий» without a relay, «Бали» without a scored format) leave it.
                Columns.SetExtraColumns(source?.Data.ExtraColumns.Select(ResultColumnInfo.ForExtra).ToList() ?? []);
                Columns.SetInapplicable(source is null ? [] : ResultColumnInfo.Inapplicable(source.Data.Groups));
            }

            if (_previewSource is null || !ReferenceEquals(file, SelectedFile))
            {
                if (_previewSource is null)
                    file.ApplyPreview(null);
                return;
            }

            // Build the document off the UI thread (it formats every shown row); snapshot the file's current
            // layout first so the background build reads a stable copy.
            var model = file.ToModel();
            var source2 = _previewSource;
            var columns = Columns.BuildSelection(); // shared across all files
            var labels = BuildLabels();
            var document = await Task.Run(() => _editor.BuildMonitorPreview(model, columns, source2, labels), ct);
            ct.ThrowIfCancellationRequested();
            if (!ReferenceEquals(file, SelectedFile))
                return; // selection changed while building

            file.ApplyPreview(document); // resumes on the UI thread — the only UI-thread work
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppendLog(string.Format(Localization.Get("Monitor.Log.Error"), ex.Message));
        }
    }

    [RelayCommand]
    private void AddFile()
    {
        // Suggest the next free rezNN.html file name (files all live in the competition's monitor folder).
        var index = Files.Count + 1;
        var name = $"rez{index:00}.html";
        var title = string.Format(Localization.Get("Monitor.File.DefaultTitle"), index);
        var vm = CreateFileVm(MonitorFile.New(name, title));
        Files.Add(vm);
        SelectedFile = vm;
        ScheduleAutoSave();
    }

    /// <summary>Opens a monitor file in the OS default browser. Saves settings first (so the current file name
    /// is on disk), generates the file once if it doesn't exist yet, then launches it. No-op without a day.</summary>
    [RelayCommand]
    private async Task OpenFileAsync(MonitorFileViewModel? file)
    {
        if (file is null || _session.CurrentEvent is null)
            return;

        if (_session.CurrentDay is null)
        {
            AppendLog(Localization.Get("Monitor.Log.NoDay"));
            return;
        }

        var fullPath = _editor.ResolveMonitorFilePath(file.Path);
        if (string.IsNullOrWhiteSpace(fullPath))
            return;

        // Make sure the file exists: persist the latest names and generate this one if needed.
        await PersistAsync();
        if (!File.Exists(fullPath))
            await GenerateOneAsync(file, CancellationToken.None);

        OpenInBrowser(fullPath);
    }

    // Builds and writes a single file once (used when opening a file that hasn't been generated yet).
    private async Task GenerateOneAsync(MonitorFileViewModel file, CancellationToken ct)
    {
        var day = _session.CurrentDay;
        if (day is null)
            return;

        var documents = await _busy.RunAsync(() => _editor.BuildMonitorDocumentsAsync(day.Id, BuildLabels(), ct));
        var name = Path.GetFileName(file.Path);
        var doc = documents.FirstOrDefault(d =>
            string.Equals(Path.GetFileName(d.Path), name, StringComparison.OrdinalIgnoreCase));
        if (doc is null)
            return;

        await WriteMonitorAsync(doc, null, ct);
    }

    // The default browser through the shared helper; best-effort (no handler / file removed is swallowed there).
    private static void OpenInBrowser(string fullPath) => OrientPyx.Presentation.Services.FileReveal.TryOpenFile(fullPath);

    [RelayCommand]
    private void RemoveFile(MonitorFileViewModel? file)
    {
        if (file is null)
            return;
        Files.Remove(file);
        if (SelectedFile == file)
            SelectedFile = Files.FirstOrDefault();
        ScheduleAutoSave();
    }

    // --- Auto-save
    // The monitor configuration persists automatically on any edit — there's no Save button. Edits are debounced
    // into ONE write, and the write runs on a pool thread (no busy overlay) so the UI never blocks. LoadAsync
    // sets a guard so filling the fields on load doesn't self-save.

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
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            AppendLog(string.Format(Localization.Get("Monitor.Log.Error"), ex.Message));
        }
    }

    // Persists the current configuration off the UI thread (no busy overlay). Callers that need the files on
    // disk before proceeding (open / start) await this directly.
    private async Task PersistAsync(CancellationToken ct = default)
    {
        if (_session.CurrentEvent is null)
            return;

        var settings = new MonitorSettings(Files.Select(f => f.ToModel()).ToList(), Columns.BuildSelection());
        await Task.Run(() => _editor.SaveMonitorSettingsAsync(settings, ct), ct);
    }

    // --- Start / stop generation

    [RelayCommand]
    private async Task StartGeneratingAsync()
    {
        if (IsGenerating || _session.CurrentEvent is null)
            return;

        if (_session.CurrentDay is null)
        {
            AppendLog(Localization.Get("Monitor.Log.NoDay"));
            return;
        }

        await PersistAsync();

        if (Files.All(f => !f.Enabled || string.IsNullOrWhiteSpace(f.Path)))
        {
            AppendLog(Localization.Get("Monitor.Log.NoFiles"));
            return;
        }

        IsGenerating = true;
        IsPaused = false;
        _runDay = _session.CurrentDay;
        _runEvent = _session.CurrentEvent?.FolderPath;
        ShowActivity();

        _runCts = new CancellationTokenSource();
        _runTask = Task.Run(() => GenerateLoopAsync(_runCts.Token));
        _log.Action("Monitor results: generation started");
    }

    [RelayCommand]
    private void StopGenerating()
    {
        if (!IsGenerating)
            return;

        _runCts?.Cancel();
        _runCts = null;
        _runTask = null;
        IsGenerating = false;
        IsPaused = false;
        HideActivity();
        AppendLog(Localization.Get("Monitor.Log.Stopped"));
        _log.Action("Monitor results: generation stopped");
    }

    // The generation loop — runs on a pool thread. Each file is rewritten on its own interval; the loop wakes
    // every second and writes any file whose interval has elapsed and whose content changed (and on the first pass).
    private async Task GenerateLoopAsync(CancellationToken ct)
    {
        // A background process never joins the undo step of the action that started it.
        using var noUndo = UndoScope.Suppress();
        var nextDue = new Dictionary<string, DateTime>();
        var written = new Dictionary<string, byte[]>();
        while (!ct.IsCancellationRequested)
        {
            if (!IsPaused)
            {
                try
                {
                    await GenerateDueAsync(nextDue, written, ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
                catch (Exception ex)
                {
                    AppendLog(string.Format(Localization.Get("Monitor.Log.Error"), ex.Message));
                }
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(TickSeconds), ct);
            }
            catch (TaskCanceledException)
            {
                break;
            }
        }
    }

    // The day and competition a running generation writes for (set on start).
    private BusinessLogic.Entities.EventDay? _runDay;
    private string? _runEvent;

    private async Task GenerateDueAsync(
        Dictionary<string, DateTime> nextDue, Dictionary<string, byte[]> written, CancellationToken ct)
    {
        var day = _runDay;
        if (day is null)
            return;

        // The loop ticks every second; the day's results are computed only when some file is due (a file switched on
        // meanwhile waits for the next one at most one interval).
        if (nextDue.Count > 0 && nextDue.Values.All(due => DateTime.UtcNow < due))
            return;

        var documents = await _editor.BuildMonitorDocumentsAsync(day.Id, BuildLabels(), ct);
        var now = DateTime.UtcNow;

        // A file switched off or renamed since is no longer tracked.
        foreach (var gone in nextDue.Keys.Except(documents.Select(d => d.Path)).ToList())
        {
            nextDue.Remove(gone);
            written.Remove(gone);
        }

        foreach (var fileDoc in documents)
        {
            if (nextDue.TryGetValue(fileDoc.Path, out var due) && now < due)
                continue; // not yet time to rewrite this file

            nextDue[fileDoc.Path] = now.AddSeconds(Math.Max(MonitorFile.MinRefreshSeconds, fileDoc.Document.RefreshSeconds));
            written.TryGetValue(fileDoc.Path, out var previous);
            if (await WriteMonitorAsync(fileDoc, previous, ct) is not { } data)
                continue; // nothing changed — the open page already shows it
            written[fileDoc.Path] = data;

            var groupCount = fileDoc.Document.Groups.Count;
            var rowCount = fileDoc.Document.Groups.Sum(g => g.Cells.Count);
            AppendLog(string.Format(
                Localization.Get("Monitor.Log.Wrote"),
                Path.GetFileName(fileDoc.Path), groupCount, rowCount));
        }

        UpdateActivityStatus(documents.Count);
    }

    // Writes one screen: the page and, beside it, its live-data script (MonitorFile.DataFileName), which the open
    // page loads every few seconds and swaps in without reloading. The page goes first, so a page that reloads for
    // a data file with new timing finds the new page. Returns the data written, or null when it equals
    // previousData and both files are still there (nothing to write).
    private async Task<byte[]?> WriteMonitorAsync(MonitorFileDocument fileDoc, byte[]? previousData, CancellationToken ct)
    {
        var dataName = MonitorFile.DataFileName(fileDoc.Path);
        var dataPath = Path.Combine(Path.GetDirectoryName(fileDoc.Path) ?? string.Empty, dataName);
        var data = _writer.WriteData(fileDoc.Document);
        if (previousData is not null && data.AsSpan().SequenceEqual(previousData)
            && File.Exists(fileDoc.Path) && File.Exists(dataPath))
            return null;

        await WriteMonitorFileAsync(fileDoc.Path, _writer.Write(fileDoc.Document, dataName), ct);
        await WriteMonitorFileAsync(dataPath, data, ct);
        return data;
    }

    // Writes a generated monitor file to its location (the built day's folder, events/<id>/day{N}) — the screen
    // lives with the day whose results it shows. The path is resolved by BuildMonitorDocumentsAsync.
    private static async Task WriteMonitorFileAsync(string path, byte[] bytes, CancellationToken ct)
    {
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        await File.WriteAllBytesAsync(path, bytes, ct);
    }

    // Gathers the localized labels the editor service needs to format the documents (it stays free of
    // ILocalizationService). Column headers come from the shared column catalogue.
    private MonitorLabels BuildLabels()
    {
        var headers = ResultColumnInfo.All.ToDictionary(
            d => d.Column, d => Localization.Get(d.LabelKey));
        return new MonitorLabels(
            ColumnHeaders: headers,
            DistanceLabel: Localization.Get("Monitor.Caption.Distance"),
            ControlCountLabel: Localization.Get("Monitor.Caption.Controls"),
            GeneratedLabel: Localization.Get("Monitor.Caption.Generated"),
            StatusDns: "DNS",
            StatusMp: "MP",
            StatusOvt: "OVT",
            StatusDnf: "DNF",
            StatusDsq: "DSQ",
            StatusRunning: Localization.Get("Monitor.Status.Running"),
            Translate: Localization.Get);
    }

    // --- Top-bar background activity

    private void ShowActivity()
    {
        IsPaused = false;
        _activity = new OutputActivity(
            Localization,
            "Activity.Monitor.Title",
            pause: PauseGenerating,
            resume: ResumeGenerating,
            stop: StopGenerating,
            openSettings: () => NavigateToSelfRequested?.Invoke(this, EventArgs.Empty));
        UpdateActivityStatus(Files.Count(f => f.Enabled));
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

    private void PauseGenerating()
    {
        if (!IsGenerating || IsPaused)
            return;
        IsPaused = true;
        UpdateActivityStatus(Files.Count(f => f.Enabled));
    }

    private void ResumeGenerating()
    {
        if (!IsGenerating || !IsPaused)
            return;
        IsPaused = false;
        UpdateActivityStatus(Files.Count(f => f.Enabled));
    }

    private void UpdateActivityStatus(int fileCount)
    {
        if (_activity is null)
            return;
        var key = IsPaused ? "Activity.Monitor.StatusPaused" : "Activity.Monitor.Status";
        _activity.StatusText = string.Format(Localization.Get(key), fileCount);
    }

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
