using System.Collections.ObjectModel;
using System.IO;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.Services.Undo;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.ViewModels.Shared;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// Spreadsheet-like rental-chip database for the CURRENT competition (chips are competition-level,
/// issued for all days, so there is no day picker). Cells auto-save in the background (debounced per
/// row) like the other grid pages. Chips can be added one-by-one, in a numbered range (bulk modal),
/// or picked up automatically from a watched readout file every N seconds (stamped with a configurable note).
/// </summary>
public sealed partial class ChipsViewModel : PageViewModelBase
{
    private static readonly TimeSpan SaveDebounce = TimeSpan.FromMilliseconds(600);

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IReadoutParserSelector _readoutParsers;
    private readonly IFileReadoutPoller _poller;
    private readonly IBusyService _busy;
    private readonly IDialogService _dialogs;
    private readonly IBackgroundActivityService _activities;
    private readonly IAppSettingsService _appSettings;
    private readonly IEventFiles _eventFiles;
    private readonly IToastService _toasts;
    private readonly Dictionary<Guid, CancellationTokenSource> _saveTimers = new();
    private readonly PendingSaves _pendingSaves = new();

    /// <summary>
    /// The top-bar background-activity handle for auto-read, created while it is active. Lets the user
    /// pause/stop/jump-here from the menu bar without opening this page. Null when auto-read is off.
    /// </summary>
    private ChipAutoReadActivity? _autoReadActivity;

    /// <summary>«Джерело зчитки»: a file another program writes, or the USB SPORTident station (shared, per computer).</summary>
    public ReadoutSourceViewModel ReadoutSource { get; }

    /// <summary>The poll interval matters only when another program writes the file; the station kicks the poll itself.</summary>
    public bool ShowAutoReadInterval => !ReadoutSource.IsStationMode;

    public ChipsViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IReadoutParserSelector readoutParsers,
        IFileReadoutPoller poller,
        IBusyService busy,
        IDialogService dialogs,
        IBackgroundActivityService activities,
        ITableLayoutStore layoutStore,
        IAppSettingsService appSettings,
        IDataChangeBus bus,
        IWorkspaceMode mode,
        IEventFiles eventFiles,
        IUndoHistory undo,
        ReadoutSourceViewModel readoutSource,
        IToastService toasts)
        : base(localization)
    {
        ReadoutSource = readoutSource;
        readoutSource.ModeChanged += () =>
        {
            OnPropertyChanged(nameof(ShowAutoReadInterval));
            UpdateActivityStatus();
            // Switched to the station while the finish reads too: the cards stay with the finish.
            if (_autoReadActivity is { } own && StationUse.GivesWayTo(own, activities, readoutSource) is { } holder)
            {
                AutoReadEnabled = false;
                StationUse.Explain(toasts, Localization, holder);
            }
        };
        Localization.PropertyChanged += (_, _) => OnPropertyChanged(nameof(PendingFileChipsText));
        UseUndo(undo);
        LayoutStore = layoutStore;
        _appSettings = appSettings;
        _editor = editor;
        _session = session;
        _readoutParsers = readoutParsers;
        _poller = poller;
        _busy = busy;
        _dialogs = dialogs;
        _activities = activities;
        _eventFiles = eventFiles;
        _toasts = toasts;
        // Live data: the pool, who holds each chip per day (participants + their day links) and the day columns.
        ObserveData(bus, session, mode, DataArea.Chips, DataArea.ParticipantDays, DataArea.Participants, DataArea.Days);

        // Singleton VM: when the competition changes, drop the previous event's rows and stop any
        // watch (the file belongs to the old event). The event can be raised on a pool thread.
        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() =>
        {
            StopAutoRead();
            LoadAsync().Forget();
        });
    }

    /// <summary>Per-competition table-view store; persists this page's table column order/width/visibility.</summary>
    public ITableLayoutStore LayoutStore { get; }

    public override string NavKey => "Nav.Chips";
    public override string TitleKey => "Page.Chips.Title";
    public override string TextKey => "Page.Chips.Text";

    /// <summary>
    /// Raised when the user clicks "go to settings" on the top-bar auto-read activity, asking the host
    /// to bring this page into view. The shell, not the page, owns navigation, so the page only signals.
    /// </summary>
    public event EventHandler? NavigateToSelfRequested;

    public ObservableCollection<RentalChipRowViewModel> Chips { get; } = [];

    /// <summary>
    /// The competition's day numbers, in order — one "assigned to" column per day. The view rebuilds the
    /// table's columns when this changes.
    /// </summary>
    [ObservableProperty]
    private IReadOnlyList<int> _dayNumbers = [];

    /// <summary>
    /// True when the app-level «Тип відмітки» is SportIdent — the only system whose chip numbers encode the card
    /// model, so the «Тип картки» / «Відміток» columns are shown. Read on each load; the view rebuilds its
    /// columns when this flips.
    /// </summary>
    [ObservableProperty]
    private bool _showCardColumns;

    /// <summary>The row selected in the grid; the Delete key acts on it.</summary>
    [ObservableProperty]
    private RentalChipRowViewModel? _selectedChip;

    // --- Auto-read panel (in-memory only; never persisted, per the session rule)

    /// <summary>Default read-out file name, in this machine's rental-chip folder (<see cref="IEventFiles.LocalReadoutDirectory"/>).</summary>
    private const string DefaultReadoutFileName = "rentchip.csv";

    // Which rows of the watched file are new since the watch started: the last of them is the chip to show. Replaced
    // when auto-read is switched on or gets another file; an interval change or a pause keeps it.
    private NewReadTracker _reads = new();

    /// <summary>
    /// Raised when auto-read picked up a chip that is in the table (just added, or already in the base): the view marks
    /// its row and scrolls to it.
    /// </summary>
    public event Action<RentalChipRowViewModel>? ChipRead;

    /// <summary>Whether the auto-read card is expanded (collapsible to save vertical space).</summary>
    [ObservableProperty]
    private bool _isAutoReadExpanded;

    /// <summary>Path of the readout file to watch. Set via the picker or typed directly.</summary>
    [ObservableProperty]
    private string _autoReadFilePath = string.Empty;

    /// <summary>Poll interval in seconds. Bound to a +/- stepper (floored at 1s by the poller).</summary>
    [ObservableProperty]
    private int _autoReadIntervalSeconds = 1;

    /// <summary>When true, the watched file is read every N seconds and new chips are added silently.</summary>
    [ObservableProperty]
    private bool _autoReadEnabled;

    /// <summary>
    /// True while auto-read is on but paused from the top-bar activity block: the toggle stays "enabled"
    /// (settings kept) yet the poller is stopped until the user resumes. The page reflects this so the
    /// in-page UI and the menu-bar block never disagree.
    /// </summary>
    [ObservableProperty]
    private bool _isAutoReadPaused;

    /// <summary>Note stamped on each chip picked up by auto-read (e.g. who is reading them in).</summary>
    [ObservableProperty]
    private string _autoReadNote = string.Empty;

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

    /// <summary>«Здача чіпів»: the shell owns navigation.</summary>
    public event EventHandler? OpenReturnRequested;

    [RelayCommand]
    private void OpenReturn() => OpenReturnRequested?.Invoke(this, EventArgs.Empty);

    [RelayCommand]
    private void ToggleAutoRead() => IsAutoReadExpanded = !IsAutoReadExpanded;

    /// <inheritdoc />
    /// <remarks>
    /// Unlike the SessionChanged handler this does NOT stop auto-read: the watched file is still this machine's
    /// and the competition is the same. Pending row saves finish first (LoadAsync cancels them, see
    /// PendingSaves); the fresh rows are then merged into the existing ones (<see cref="RowSync"/>), so the
    /// selected chip and the scroll position survive and only the cells that changed repaint.
    /// </remarks>
    protected override async Task ReloadAsync(CancellationToken cancellationToken = default)
    {
        await _pendingSaves.WaitAsync();
        await LoadCoreAsync(merge: true);
        if (SelectedChip is { } selected && !Chips.Contains(selected))
            SelectedChip = null;
    }

    /// <inheritdoc />
    public override Task FlushPendingWritesAsync() => _pendingSaves.WaitAsync();

    /// <inheritdoc />
    public override void OnUndoApplied(BusinessLogic.Models.UndoRevertResult result)
    {
        if (result.RowIds is { Count: > 0 } ids && Chips.FirstOrDefault(r => ids.Contains(r.Id)) is { } row)
            SelectedChip = row;
    }

    /// <summary>Reloads the chips for the current competition. Called when the page is shown.</summary>
    public async Task LoadAsync()
    {
        CancelAllTimers();
        await LoadCoreAsync(merge: false);
    }

    // Reads the pool and either rebuilds the rows (first open / session switch) or merges them in place.
    private async Task LoadCoreAsync(bool merge)
    {
        // Pre-fill the watch path with the per-competition default (chips/rentchip.csv). Done before
        // the await so it lands even when the page is first shown; the file itself is only created
        // when auto-read is switched on. Leave a user-customised path alone.
        // The folder is this machine's (IEventFiles.LocalReadoutDirectory): the competition's chips folder locally, a local
        // per-host folder on a station — the reader is plugged into this computer in either role (П17).
        if (_session.CurrentEvent is { } ev && string.IsNullOrWhiteSpace(AutoReadFilePath))
            AutoReadFilePath = Path.Combine(_eventFiles.LocalReadoutDirectory(ev.FolderPath, ev.Identifier, null), DefaultReadoutFileName);

        var chips = await _busy.RunAsync(() => _editor.GetRentalChipsAsync());
        // Who holds each chip on each day — populates the read-only per-day "assigned to" columns.
        var holders = await _busy.RunAsync(() => _editor.GetRentalChipHoldersByDayAsync());
        ShowCardColumns = await _appSettings.GetReadoutTypeAsync() == BusinessLogic.Enums.ReadoutType.SportIdent;

        if (!merge)
        {
            foreach (var existing in Chips)
                existing.PropertyChanged -= OnRowPropertyChanged;
            Chips.Clear();
        }

        // Only swap the day list when it actually changed, so the view rebuilds its columns just then.
        if (!DayNumbers.SequenceEqual(holders.DayNumbers))
            DayNumbers = holders.DayNumbers;

        IReadOnlyList<string> HoldersOf(RentalChip chip) =>
            holders.HoldersByChip.TryGetValue(chip.Number.Trim(), out var names) ? names : [];

        RowSync.Sync(Chips, chips,
            itemKey: chip => chip.Id,
            rowKey: row => row.Id,
            create: chip =>
            {
                var row = CreateRow(chip);
                row.DayHolders = HoldersOf(chip);
                return row;
            },
            update: (row, chip) => row.Apply(chip, HoldersOf(chip)),
            removed: row => row.PropertyChanged -= OnRowPropertyChanged);

        RefreshDuplicates();
        RefreshPendingFileChips();
    }

    // Flags every row whose number collides with another chip (numbers must be unique per competition).
    // Duplicates are never saved — UpdateRentalChipAsync reverts a colliding edit — but the DB revert is
    // silent, so this drives a red cell tint that tells the user the number can't be used. Recomputed on
    // load and after each number edit; blank numbers never count as duplicates.
    private void RefreshDuplicates()
    {
        var counts = new Dictionary<string, int>(OrientPyx.Plugins.Sdk.Toolkit.TextKey.Comparer);
        foreach (var row in Chips)
        {
            var number = (row.Number ?? string.Empty).Trim();
            if (number.Length == 0)
                continue;
            counts[number] = counts.TryGetValue(number, out var n) ? n + 1 : 1;
        }

        foreach (var row in Chips)
        {
            var number = (row.Number ?? string.Empty).Trim();
            row.IsDuplicate = number.Length > 0 && counts.TryGetValue(number, out var n) && n > 1;
        }
    }

    private RentalChipRowViewModel CreateRow(RentalChip chip)
    {
        var vm = new RentalChipRowViewModel(chip, Localization, RequestRowSave);
        vm.PropertyChanged += OnRowPropertyChanged;
        return vm;
    }

    // Number edits can change row order (the store sorts by number), but reordering live would be
    // jarring mid-edit; the page simply re-sorts on its next reload. A number change can, however, create
    // or clear a duplicate, so re-flag collisions live for the red cell tint. (Ignore our own IsDuplicate
    // write to avoid re-entering.)
    private void OnRowPropertyChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        // A row being applied by a live refresh is re-flagged once, after the whole sync.
        if (e.PropertyName == nameof(RentalChipRowViewModel.Number) && sender is RentalChipRowViewModel { IsApplying: false })
            RefreshDuplicates();
    }

    [RelayCommand]
    private async Task AddChipAsync()
    {
        if (_session.CurrentEvent is null)
            return;

        // Numbers are unique in the base, a blank one included: a number just typed is saved first, and while a row still
        // has none, that row is shown instead of a second blank one.
        await FlushPendingWritesAsync();
        if (Chips.FirstOrDefault(r => string.IsNullOrWhiteSpace(r.Number)) is { } blank)
        {
            ShowAddedRow(blank);
            return;
        }

        // Persist immediately so the new row carries its real id for later debounced updates.
        var step = CaptureUndoAction(Localization.Get("Undo.Label.AddRow"));
        var chip = await _busy.RunAsync(() => RunUndoAsync(step, () => _editor.AddRentalChipAsync()));
        var row = CreateRow(chip);
        Chips.Add(row);
        ShowAddedRow(row);
    }

    [RelayCommand]
    private async Task BulkAddAsync()
    {
        if (_session.CurrentEvent is null)
            return;

        var dialog = new BulkAddChipsViewModel(Localization);
        var result = await _dialogs.ShowBulkAddChipsAsync(dialog);
        if (result is null)
            return;

        // One undo step for the whole range. The rows are merged in afterwards (ReloadAsync), so an edit still being
        // saved is written, not dropped.
        var before = Chips.Select(r => r.Id).ToHashSet();
        var step = CaptureUndoAction(Localization.Get("Chips.BulkAdd"));
        await _busy.RunAsync(() => RunUndoAsync(step, () =>
            _editor.AddRentalChipRangeAsync(result.StartNumber, result.Count, result.Note)));
        await ReloadAsync();
        ShowAddedRow(Chips.FirstOrDefault(r => !before.Contains(r.Id)));
    }

    // Wipes the whole rental-chip database for the current competition after a confirmation. Cancels
    // any pending row saves first so a debounced update can't resurrect a row mid-clear.
    [RelayCommand]
    private async Task ClearChipsAsync()
    {
        if (_session.CurrentEvent is null || Chips.Count == 0)
            return;

        var confirmed = await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
            Localization,
            titleKey: "Chips.Clear.ConfirmTitle",
            messageKey: "Chips.Clear.ConfirmMessage"));
        if (!confirmed)
            return;

        CancelAllTimers();
        await _busy.RunAsync(() => _editor.ClearRentalChipsAsync());
        await LoadAsync();
    }

    // The grid's delete button binds to this command. A plain click confirms first; Ctrl+Click and
    // the Delete key route through the no-confirm/selected variants below.
    [RelayCommand]
    private Task DeleteChipAsync(RentalChipRowViewModel? row) => RemoveChipAsync(row, skipConfirm: false);

    public Task DeleteChipNoConfirmAsync(RentalChipRowViewModel? row) => RemoveChipAsync(row, skipConfirm: true);

    /// <summary>Deletes the currently selected chip (Delete key); confirms unless skipConfirm.</summary>
    public Task DeleteSelectedChipAsync(bool skipConfirm) => RemoveChipAsync(SelectedChip, skipConfirm);

    private async Task RemoveChipAsync(RentalChipRowViewModel? row, bool skipConfirm)
    {
        if (row is null)
            return;

        var confirmed = false;
        if (!skipConfirm)
        {
            confirmed = await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
                Localization,
                titleKey: "Chips.Delete.ConfirmTitle",
                messageKey: "Chips.Delete.ConfirmMessage"));
            if (!confirmed)
                return;
        }

        var step = CaptureUndoAction(string.Format(Localization.Get("Undo.Label.DeleteRow"), RowName(row)));

        if (_saveTimers.TryGetValue(row.Id, out var cts))
        {
            cts.Cancel();
            _saveTimers.Remove(row.Id);
        }

        // Remove from the grid immediately and run the SQLite delete in the background — the user
        // never waits on the DB for a delete. If the removed row was the focused one, move the
        // selection onto its neighbour so the grid keeps a sensible focus instead of clearing it.
        row.PropertyChanged -= OnRowPropertyChanged;
        if (ReferenceEquals(SelectedChip, row))
            SelectedChip = GridSelection.NeighbourAfterRemoval(Chips, row);
        Chips.Remove(row);

        // Removing one of a duplicate pair may leave the other as the sole holder of that number —
        // re-flag collisions so the freed row loses its red tint without waiting for a reload.
        RefreshDuplicates();

        var id = row.Id;
        _ = RunUndoAsync(step, () => _editor.DeleteRentalChipAsync(id));

        // The confirmation modal stole keyboard focus to the overlay; pull it back to the grid
        // (now on the new selected row) so focus doesn't end up on the top menu.
        if (confirmed)
            RequestGridFocus();
    }

    // --- Auto-read wiring

    partial void OnAutoReadEnabledChanged(bool value)
    {
        if (value)
        {
            _reads = new NewReadTracker();
            StartAutoRead();
            ShowActivity();
        }
        else
        {
            _poller.Stop();
            DismissPendingFileChips();
            HideActivity();
        }
    }

    // A path or interval change while watching restarts the poll with the new settings. Skip the
    // restart while paused — the poller is intentionally stopped and Resume will pick up the new value.
    partial void OnAutoReadFilePathChanged(string value)
    {
        _reads = new NewReadTracker();
        DismissPendingFileChips();
        if (AutoReadEnabled && !IsAutoReadPaused)
            StartAutoRead();
        UpdateActivityStatus();
    }

    partial void OnAutoReadIntervalSecondsChanged(int value)
    {
        if (AutoReadEnabled && !IsAutoReadPaused)
            StartAutoRead();
        UpdateActivityStatus();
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

        var interval = TimeSpan.FromSeconds(Math.Max(1, AutoReadIntervalSeconds));
        _poller.Start(AutoReadFilePath, interval, OnPolledContentAsync, NewFileHeaderAsync);
    }

    // The header a brand-new read-out file is seeded with (ReaderUI appends to an existing file without one).
    private async Task<string?> NewFileHeaderAsync() => (await _readoutParsers.GetCurrentAsync()).NewFileHeader;

    // Runs on a pool thread (the poller's loop). Parse + import are synchronous SQLite work, so they
    // stay off the UI thread; only the reload hops back. Silent: it just merges new chips.
    private async Task OnPolledContentAsync(string content)
    {
        if (_session.CurrentEvent is null)
            return;
        var reads = _reads;
        if (string.IsNullOrWhiteSpace(content))
        {
            // An empty file has no history: the first chip written to it is already a new read.
            reads.Extract(new BusinessLogic.Models.ChipReadData());
            return;
        }

        try
        {
            var parser = await _readoutParsers.GetCurrentAsync();
            var data = parser.Parse(content);
            // Only the rows that appeared since the last tick go to the base: a chip deleted or renumbered there must not
            // come back from its old row. What the file held before the watch is offered, never added silently.
            if (!reads.IsPrimed)
            {
                reads.Extract(data);
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (!ReferenceEquals(reads, _reads))
                        return;
                    _pendingFileChips = data.Records.Select(r => BusinessLogic.Models.ChipText.Clean(r.ChipNumber)).ToList();
                    RefreshPendingFileChips();
                });
                return;
            }
            var fresh = reads.Peek(data);
            if (fresh.Count == 0)
                return;
            var result = await _editor.ImportRentalChipsAsync(ChipsOf(fresh), note: AutoReadNote);
            reads.Extract(data);
            var latest = fresh[^1];
            // Merge the new chips into the table (same competition, same machine): the rows being edited keep
            // their pending saves and the table does not repaint.
            await Dispatcher.UIThread.InvokeAsync(async () =>
            {
                if (result.Added > 0)
                {
                    await _pendingSaves.WaitAsync();
                    await LoadCoreAsync(merge: true);
                }
                ShowReadChip(latest);
            });
        }
        catch (ReadoutFormatException)
        {
            // Not a readable readout file right now (e.g. half-written); skip this tick.
        }
    }

    // The chips the watched file held when the watch started and the base did not. Only ever shrinks: a chip deleted
    // from the table while the bar is shown is not offered back.
    private IReadOnlyList<string> _pendingFileChips = [];

    /// <summary>«У файлі є чіпи, яких немає в базі: N».</summary>
    public string PendingFileChipsText => string.Format(Localization.Get("Chips.AutoRead.Pending"), _pendingFileChips.Count);

    public bool HasPendingFileChips => _pendingFileChips.Count > 0;

    /// <summary>The first numbers, so the user recognises a chip they deleted themselves.</summary>
    public string PendingFileChipsNumbers => string.Join(", ", _pendingFileChips.Take(8)) + (_pendingFileChips.Count > 8 ? "…" : string.Empty);

    private static BusinessLogic.Models.ChipReadData ChipsOf(IEnumerable<string> numbers) => new()
    {
        Records = numbers.Select(n => new BusinessLogic.Models.ChipReadRecord { ChipNumber = n }).ToList(),
    };

    private void RefreshPendingFileChips()
    {
        var known = new HashSet<string>(Chips.Select(r => (r.Number ?? string.Empty).Trim()), OrientPyx.Plugins.Sdk.Toolkit.TextKey.Comparer);
        _pendingFileChips = _pendingFileChips.Where(n => n.Length > 0 && known.Add(n)).ToList();
        OnPropertyChanged(nameof(HasPendingFileChips));
        OnPropertyChanged(nameof(PendingFileChipsText));
        OnPropertyChanged(nameof(PendingFileChipsNumbers));
    }

    [RelayCommand]
    private async Task AddPendingFileChipsAsync()
    {
        var numbers = _pendingFileChips;
        if (_session.CurrentEvent is null || numbers.Count == 0)
            return;
        var before = Chips.Select(r => r.Id).ToHashSet();
        var step = CaptureUndoAction(Localization.Get("Undo.Label.AddRow"));
        await _busy.RunAsync(() => RunUndoAsync(step, () => _editor.ImportRentalChipsAsync(ChipsOf(numbers), note: AutoReadNote)));
        DismissPendingFileChips();
        await ReloadAsync();
        ShowAddedRow(Chips.FirstOrDefault(r => !before.Contains(r.Id)));
    }

    [RelayCommand]
    private void DismissPendingFileChips()
    {
        _pendingFileChips = [];
        RefreshPendingFileChips();
    }

    // Marks the chip just read and scrolls to it: rows are sorted by number, so a new one can land anywhere. A chip
    // already in the base is shown too. Never while a cell is being edited: the row must not move away under the typing.
    private void ShowReadChip(string? number)
    {
        if (number is null || IsEditingCell)
            return;
        var key = BusinessLogic.Models.ChipText.Clean(number);
        var row = Chips.FirstOrDefault(r =>
            OrientPyx.Plugins.Sdk.Toolkit.TextKey.Comparer.Equals((r.Number ?? string.Empty).Trim(), key));
        if (row is null)
            return;
        SelectedChip = row;
        ChipRead?.Invoke(row);
    }

    // Used on competition switch: turning the toggle off runs OnAutoReadEnabledChanged → Stop, which
    // is idempotent, so a plain assignment both stops the poll and reflects it in the UI.
    private void StopAutoRead() => AutoReadEnabled = false;

    // --- Top-bar background activity

    // Creates the activity handle and registers it so the menu-bar block shows auto-read while it runs.
    private void ShowActivity()
    {
        IsAutoReadPaused = false;
        _autoReadActivity = new ChipAutoReadActivity(
            Localization,
            pause: PauseAutoRead,
            resume: ResumeAutoRead,
            stop: StopAutoRead,
            openSettings: () => NavigateToSelfRequested?.Invoke(this, EventArgs.Empty));
        UpdateActivityStatus();
        _activities.Register(_autoReadActivity);
    }

    // Removes the activity from the block (on Stop or competition switch).
    private void HideActivity()
    {
        IsAutoReadPaused = false;
        if (_autoReadActivity is null)
            return;
        _activities.Unregister(_autoReadActivity);
        _autoReadActivity = null;
    }

    // Pause: stop the poller but keep the toggle on and the path intact, so Resume restarts cleanly.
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

    // Keeps the activity's status line in sync with the watched file / interval / paused state.
    private void UpdateActivityStatus()
    {
        if (_autoReadActivity is null)
            return;

        var fileName = string.IsNullOrWhiteSpace(AutoReadFilePath)
            ? "—"
            : Path.GetFileName(AutoReadFilePath);
        _autoReadActivity.StatusText = ReadoutSource.IsStationMode
            ? string.Format(Localization.Get(IsAutoReadPaused ? "Activity.ChipAutoRead.StatusStationPaused" : "Activity.ChipAutoRead.StatusStation"),
                fileName, ReadoutSource.PortShortName)
            : string.Format(Localization.Get(IsAutoReadPaused ? "Activity.ChipAutoRead.StatusPaused" : "Activity.ChipAutoRead.Status"),
                fileName, AutoReadIntervalSeconds);
    }

    // --- Debounced save

    // The undo step is captured here, at the change (the write is debounced); a refresh applying stored values has none.
    private void RequestRowSave(RentalChipRowViewModel row, string columnKey)
    {
        if (row.IsApplying)
            return;
        var step = CaptureUndo(UndoLabel(columnKey, RowName(row)));

        if (_saveTimers.TryGetValue(row.Id, out var existing))
            existing.Cancel();

        var cts = new CancellationTokenSource();
        _saveTimers[row.Id] = cts;
        _pendingSaves.Track(SaveRowDebouncedAsync(row, step, cts.Token));
    }

    private async Task SaveRowDebouncedAsync(RentalChipRowViewModel row, UndoEntry? step, CancellationToken token)
    {
        try
        {
            await Task.Delay(SaveDebounce, token);
            var entity = row.ToEntity();
            await RunUndoAsync(step, () => _editor.UpdateRentalChipAsync(entity, token));
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    // The row's name in an undo label: its number, else «Прокатний чіп» for a blank one.
    private string RowName(RentalChipRowViewModel row)
        => string.IsNullOrWhiteSpace(row.Number) ? Localization.Get("Undo.Entity.RentalChip") : row.Number.Trim();

    private void CancelAllTimers()
    {
        foreach (var cts in _saveTimers.Values)
            cts.Cancel();
        _saveTimers.Clear();
    }
}
