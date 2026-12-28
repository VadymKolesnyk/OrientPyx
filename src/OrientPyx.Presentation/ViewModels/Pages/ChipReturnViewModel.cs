using System.Collections.ObjectModel;
using System.IO;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Presentation.Services.Undo;
using OrientPyx.Presentation.ViewModels.Dialogs;
using OrientPyx.Presentation.ViewModels.Shared;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>Which chips the table of «Здача чіпів» shows.</summary>
public enum ChipReturnFilter
{
    Missing,
    Returned,
    NotIssued,
    All
}

/// <summary>
/// «Здача чіпів»: rental chips are read one by one and the list of those not handed back shrinks; for each of them it
/// says who had it on every day. One return covers all days. The finish read-out never marks a chip as returned: this
/// page has its own watch and its own file (<c>chips/return.csv</c>).
/// </summary>
public sealed partial class ChipReturnViewModel : PageViewModelBase
{
    private const string DefaultFileName = "return.csv";
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(1);

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IReadoutParserSelector _readoutParsers;
    private readonly IFileReadoutPoller _poller;
    private readonly IBusyService _busy;
    private readonly IDialogService _dialogs;
    private readonly IToastService _toasts;
    private readonly IDesktopAlerts _alerts;
    private readonly IBackgroundActivityService _activities;
    private readonly IAppSettingsService _appSettings;
    private readonly IEventFiles _eventFiles;

    private readonly List<ChipReturnRowViewModel> _all = [];
    private NewReadTracker _reads = new();
    private ChipReturnActivity? _activity;
    private string? _fileEvent;
    private ChipReturnResult? _last;

    public ChipReturnViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IReadoutParserSelector readoutParsers,
        IFileReadoutPoller poller,
        IBusyService busy,
        IDialogService dialogs,
        IToastService toasts,
        IDesktopAlerts alerts,
        IBackgroundActivityService activities,
        ITableLayoutStore layoutStore,
        IAppSettingsService appSettings,
        IDataChangeBus bus,
        IWorkspaceMode mode,
        IEventFiles eventFiles,
        IUndoHistory undo,
        ReadoutSourceViewModel readoutSource)
        : base(localization)
    {
        _editor = editor;
        _session = session;
        _readoutParsers = readoutParsers;
        _poller = poller;
        _busy = busy;
        _dialogs = dialogs;
        _toasts = toasts;
        _alerts = alerts;
        _activities = activities;
        _appSettings = appSettings;
        _eventFiles = eventFiles;
        LayoutStore = layoutStore;
        ReadoutSource = readoutSource;
        UseUndo(undo);
        ObserveData(bus, session, mode, DataArea.Chips, DataArea.ParticipantDays, DataArea.Participants, DataArea.Days,
            DataArea.Groups, DataArea.Clubs);

        readoutSource.ModeChanged += OnReadoutSourceModeChanged;
        readoutSource.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ReadoutSourceViewModel.IsStatusError))
                RaiseReadingSummary();
        };
        Localization.PropertyChanged += (_, _) => RaiseTexts();
        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(OnSessionChanged);
    }

    public ReadoutSourceViewModel ReadoutSource { get; }

    public ITableLayoutStore LayoutStore { get; }

    public override string NavKey => "Nav.ChipReturn";
    public override string TitleKey => "Page.ChipReturn.Title";
    public override string TextKey => "Page.ChipReturn.Text";

    /// <summary>«До чіпів»: the shell owns navigation.</summary>
    public event EventHandler? BackRequested;

    /// <summary>The top-bar activity's «go to the page».</summary>
    public event EventHandler? NavigateToSelfRequested;

    // ── Table

    /// <summary>The rows of the chosen tab.</summary>
    public ObservableCollection<ChipReturnRowViewModel> Rows { get; } = [];

    [ObservableProperty]
    private IReadOnlyList<int> _dayNumbers = [];

    [ObservableProperty]
    private bool _showCardColumn;

    [ObservableProperty]
    private ChipReturnRowViewModel? _selectedRow;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsMissingTab), nameof(IsReturnedTab), nameof(IsNotIssuedTab), nameof(IsAllTab),
        nameof(ShowNothingMissing))]
    private ChipReturnFilter _filter = ChipReturnFilter.Missing;

    partial void OnFilterChanged(ChipReturnFilter value) => RefreshRows();

    public bool IsMissingTab => Filter == ChipReturnFilter.Missing;
    public bool IsReturnedTab => Filter == ChipReturnFilter.Returned;
    public bool IsNotIssuedTab => Filter == ChipReturnFilter.NotIssued;
    public bool IsAllTab => Filter == ChipReturnFilter.All;

    [RelayCommand]
    private void ShowTab(ChipReturnFilter filter) => Filter = filter;

    // ── Counters

    public int IssuedCount => _all.Count(r => r.Item.IsIssued);
    public int ReturnedCount => _all.Count(r => r.Item is { IsIssued: true, IsReturned: true });
    public int MissingCount => IssuedCount - ReturnedCount;

    /// <summary>The progress bar's end; never 0, which the bar would draw as full.</summary>
    public int ProgressMaximum => Math.Max(1, IssuedCount);

    public bool AllReturned => IssuedCount > 0 && MissingCount == 0;
    public bool HasMissing => MissingCount > 0;
    public bool ShowNothingMissing => IsMissingTab && AllReturned;

    public string ReturnedCountText => Format("ChipReturn.Count.Returned", ReturnedCount, IssuedCount);
    public string MissingCountText => IssuedCount == 0
        ? Localization.Get("ChipReturn.Count.NoneIssued")
        : AllReturned ? Localization.Get("ChipReturn.Count.AllBack") : Format("ChipReturn.Count.Missing", MissingCount);

    public string MissingTabText => Format("ChipReturn.Tab.Missing", MissingCount);
    public string ReturnedTabText => Format("ChipReturn.Tab.Returned", ReturnedCount);
    public string NotIssuedTabText => Format("ChipReturn.Tab.NotIssued", _all.Count - IssuedCount);
    public string AllTabText => Format("ChipReturn.Tab.All", _all.Count);

    private string Format(string key, params object[] args) => string.Format(Localization.Get(key), args);

    // ── The last chip

    public bool HasLast => _last is not null;
    public bool IsLastReturned => _last?.Outcome == ChipReturnOutcome.Returned;
    public bool IsLastNeutral => _last?.Outcome is ChipReturnOutcome.AlreadyReturned or ChipReturnOutcome.NotIssued;
    public bool IsLastWrong => _last?.Outcome == ChipReturnOutcome.NotRental;
    public bool CanCancelLast => _last?.Outcome is ChipReturnOutcome.Returned or ChipReturnOutcome.NotIssued;

    public string LastTitle => _last is null ? string.Empty : Format($"ChipReturn.Last.{_last.Outcome}", _last.Chip.Number);

    public string LastText
    {
        get
        {
            if (_last is not { } last)
                return string.Empty;
            var lines = new List<string>();
            if (last.Outcome == ChipReturnOutcome.AlreadyReturned)
                lines.Add(Format("ChipReturn.Last.At", ChipReturnRowViewModel.TimeText(last.Chip.ReturnedAt)));
            if (last.Outcome == ChipReturnOutcome.NotRental)
                lines.Add(Localization.Get(last.Chip.IsIssued ? "ChipReturn.Last.Own" : "ChipReturn.Last.Stranger"));
            if (last.Outcome == ChipReturnOutcome.NotIssued)
                lines.Add(Localization.Get("ChipReturn.Last.NoHolder"));
            // One line per person, with all their days: the days are told apart only when the chip changed hands.
            foreach (var holder in last.Chip.Holders.Zip(last.DayNumbers).Where(x => x.First.Length > 0).GroupBy(x => x.First))
            {
                var days = holder.Select(x => x.Second).ToList();
                lines.Add(last.DayNumbers.Count == 1 ? holder.Key
                    : Format(days.Count == 1 ? "ChipReturn.Last.Day" : "ChipReturn.Last.Days", string.Join(", ", days), holder.Key));
            }
            return string.Join("\n", lines);
        }
    }

    private void ShowLast(ChipReturnResult? result)
    {
        _last = result;
        RaiseLast();
    }

    private void RaiseLast()
    {
        foreach (var name in new[]
                 {
                     nameof(HasLast), nameof(IsLastReturned), nameof(IsLastNeutral), nameof(IsLastWrong),
                     nameof(CanCancelLast), nameof(LastTitle), nameof(LastText)
                 })
            OnPropertyChanged(name);
    }

    private void RaiseCounters()
    {
        foreach (var name in new[]
                 {
                     nameof(IssuedCount), nameof(ReturnedCount), nameof(MissingCount), nameof(ProgressMaximum),
                     nameof(AllReturned), nameof(HasMissing), nameof(ShowNothingMissing), nameof(ReturnedCountText),
                     nameof(MissingCountText), nameof(MissingTabText), nameof(ReturnedTabText), nameof(NotIssuedTabText),
                     nameof(AllTabText)
                 })
            OnPropertyChanged(name);
    }

    private void RaiseTexts()
    {
        RaiseCounters();
        RaiseLast();
        RaiseReadingSummary();
        UpdateActivityStatus();
    }

    // ── Loading

    public async Task LoadAsync()
    {
        if (_session.CurrentEvent is { } ev && _fileEvent != ev.FolderPath)
        {
            _fileEvent = ev.FolderPath;
            FilePath = Path.Combine(_eventFiles.LocalReadoutDirectory(ev.FolderPath, ev.Identifier, null), DefaultFileName);
        }

        var list = await _busy.RunAsync(() => _editor.GetChipReturnsAsync());
        ShowCardColumn = await _appSettings.GetReadoutTypeAsync() == ReadoutType.SportIdent;
        if (!DayNumbers.SequenceEqual(list.DayNumbers))
            DayNumbers = list.DayNumbers;

        var known = _all.ToDictionary(r => r.Id);
        _all.Clear();
        foreach (var item in list.Chips)
        {
            if (known.TryGetValue(item.Id, out var row))
                row.Item = item;
            else
                row = new ChipReturnRowViewModel(item);
            _all.Add(row);
        }

        // The last chip's return was taken back (Ctrl+Z, another computer): its notice no longer holds.
        if (CanCancelLast && _all.All(r => r.Id != _last!.Chip.Id || !r.Item.IsReturned))
            ShowLast(null);
        RefreshRows();
    }

    protected override Task ReloadAsync(CancellationToken cancellationToken = default) => LoadAsync();

    private void OnSessionChanged()
    {
        // A day switch within the competition changes nothing here: the return is for all days.
        if (_session.CurrentEvent?.FolderPath == _fileEvent)
            return;
        ReadingEnabled = false;
        ShowLast(null);
        _all.Clear();
        RefreshRows();
        if (IsActive)
            LoadAsync().Forget();
    }

    private void RefreshRows()
    {
        IEnumerable<ChipReturnRowViewModel> rows = Filter switch
        {
            ChipReturnFilter.Missing => _all.Where(r => r.Item is { IsIssued: true, IsReturned: false }),
            ChipReturnFilter.Returned => _all.Where(r => r.Item is { IsIssued: true, IsReturned: true })
                .OrderByDescending(r => r.Item.ReturnedAt),
            ChipReturnFilter.NotIssued => _all.Where(r => !r.Item.IsIssued),
            _ => _all
        };
        RowSync.Sync(Rows, rows.ToList(), itemKey: r => r.Id, rowKey: r => r.Id, create: r => r, update: (_, _) => { }, removed: _ => { });
        if (SelectedRow is { } selected && !Rows.Contains(selected))
            SelectedRow = null;
        RaiseCounters();
    }

    // ── Taking chips back

    [ObservableProperty]
    private string _manualNumber = string.Empty;

    [RelayCommand]
    private async Task SubmitManualAsync()
    {
        var number = ManualNumber.Trim();
        if (number.Length == 0)
            return;
        await AcceptAsync(number);
        ManualNumber = string.Empty;
    }

    private async Task AcceptAsync(string number)
    {
        if (_session.CurrentEvent is null)
            return;
        // A step only for a chip about to be marked: a chip already back or a foreign one writes nothing to undo.
        var expected = _all.Any(r => !r.Item.IsReturned && OrientPyx.Plugins.Sdk.Toolkit.TextKey.Same(r.Number.Trim(), number.Trim()));
        var step = expected ? CaptureUndoAction(Format("Undo.Label.ChipReturn", number.Trim())) : null;
        var result = await RunUndoAsync(step, () => _editor.ReturnChipAsync(number));

        ShowLast(result);
        if (result.Outcome == ChipReturnOutcome.NotRental)
        {
            _alerts.Play(FinishAlert.UnknownChip);
            return;
        }
        if (_all.FirstOrDefault(r => r.Id == result.Chip.Id) is { } row)
        {
            row.Item = result.Chip;
            RefreshRows();
        }
        else
        {
            await LoadAsync();
        }
    }

    /// <summary>«Скасувати» on the last chip.</summary>
    [RelayCommand]
    private async Task CancelLastAsync()
    {
        if (!CanCancelLast || _last is not { } last)
            return;
        ShowLast(null);
        await SetReturnedAsync([last.Chip.Id], returned: false, Format("Undo.Label.ChipReturnCancel", last.Chip.Number));
    }

    /// <summary>«Додати до прокатних»: a rental chip missing from the base is added to it and taken back at once.</summary>
    [RelayCommand]
    private async Task AddLastToRentalAsync()
    {
        if (!IsLastWrong || _last is not { } last)
            return;
        var number = last.Chip.Number;
        var data = new ChipReadData { Records = [new ChipReadRecord { ChipNumber = number }] };
        var step = CaptureUndoAction(Format("Undo.Label.ChipReturn", number));
        var result = await _busy.RunAsync(() => RunUndoAsync(step, async () =>
        {
            await _editor.ImportRentalChipsAsync(data, note: string.Empty);
            return await _editor.ReturnChipAsync(number);
        }));
        ShowLast(result);
        await LoadAsync();
    }

    /// <summary>The table's row action (F8): marks the rows as returned when any is not, else takes the marks off.</summary>
    public string? RowActionLabel(IReadOnlyList<object> rows)
    {
        var chips = rows.OfType<ChipReturnRowViewModel>().ToList();
        if (chips.Count == 0)
            return null;
        var label = Localization.Get(chips.Any(r => !r.Item.IsReturned) ? "ChipReturn.Mark" : "ChipReturn.Unmark");
        return chips.Count == 1 ? label : Format("Undo.Label.RowAction", label, chips.Count);
    }

    public Task ToggleReturnedAsync(IReadOnlyList<object> rows)
    {
        var chips = rows.OfType<ChipReturnRowViewModel>().ToList();
        if (chips.Count == 0)
            return Task.CompletedTask;
        var returned = chips.Any(r => !r.Item.IsReturned);
        var ids = chips.Where(r => r.Item.IsReturned != returned).Select(r => r.Id).ToList();
        return SetReturnedAsync(ids, returned, RowActionLabel(rows)!);
    }

    /// <summary>«Почати заново»: takes every mark off, after a confirmation.</summary>
    [RelayCommand]
    private async Task ResetAsync()
    {
        var ids = _all.Where(r => r.Item.IsReturned).Select(r => r.Id).ToList();
        if (ids.Count == 0 || !await _dialogs.ConfirmAsync(new ConfirmDialogViewModel(
                Localization, "ChipReturn.Reset.ConfirmTitle", "ChipReturn.Reset.ConfirmMessage", confirmKey: "ChipReturn.Reset")))
            return;
        ShowLast(null);
        await SetReturnedAsync(ids, returned: false, Localization.Get("ChipReturn.Reset"));
    }

    private async Task SetReturnedAsync(IReadOnlyList<Guid> ids, bool returned, string label)
    {
        var step = CaptureUndoAction(label);
        await _busy.RunAsync(() => RunUndoAsync(step, () => _editor.SetChipsReturnedAsync(ids, returned)));
        await LoadAsync();
    }

    [RelayCommand]
    private void Back() => BackRequested?.Invoke(this, EventArgs.Empty);

    // ── Reading

    /// <summary>The file read in file mode; the station writes into it too.</summary>
    [ObservableProperty]
    private string _filePath = string.Empty;

    [ObservableProperty]
    private bool _readingEnabled;

    /// <summary>The reading card is unfolded: the source and the file. The start button stays in its header either way.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ShowFile), nameof(ShowReadingSummary))]
    private bool _isReadingExpanded = true;

    [RelayCommand]
    private void ToggleReading() => IsReadingExpanded = !IsReadingExpanded;

    public bool ShowFile => IsReadingExpanded && ReadoutSource.IsFileMode;

    /// <summary>Folded while it reads: the title gives way to where from and, at a station, its state.</summary>
    public bool ShowReadingSummary => ReadingEnabled && !IsReadingExpanded;

    /// <summary>The folded card's dot: amber when the station reports a problem.</summary>
    public bool IsReadingFine => !(ReadoutSource.IsStationMode && ReadoutSource.IsStatusError);

    public string ReadingSummary => ReadoutSource.IsStationMode
        ? string.Join("  ·  ", Localization.Get("FinishRead.AutoRead.Summary.Running"), ReadoutSource.PortShortName, ReadoutSource.StatusText)
        : string.Join("  ·  ", Localization.Get("FinishRead.AutoRead.Summary.Running"), Path.GetFileName(FilePath));

    private void RaiseReadingSummary()
    {
        OnPropertyChanged(nameof(ShowReadingSummary));
        OnPropertyChanged(nameof(IsReadingFine));
        OnPropertyChanged(nameof(ReadingSummary));
    }

    [RelayCommand]
    private void StartStopReading()
    {
        if (!ReadingEnabled && StationUse.Holder(_activities, ReadoutSource) is { } holder)
        {
            StationUse.Explain(_toasts, Localization, holder);
            return;
        }
        ReadingEnabled = !ReadingEnabled;
    }

    partial void OnReadingEnabledChanged(bool value)
    {
        // Like the finish: once it reads, the settings make room for the chips.
        if (value)
            IsReadingExpanded = false;
        RaiseReadingSummary();
        if (value)
        {
            StartWatch();
            _activity = new ChipReturnActivity(Localization, () => ReadingEnabled = false,
                () => NavigateToSelfRequested?.Invoke(this, EventArgs.Empty));
            UpdateActivityStatus();
            _activities.Register(_activity);
            return;
        }
        _poller.Stop();
        if (_activity is { } activity)
            _activities.Unregister(activity);
        _activity = null;
    }

    partial void OnFilePathChanged(string value)
    {
        if (ReadingEnabled)
            StartWatch();
        UpdateActivityStatus();
        RaiseReadingSummary();
    }

    // What the file already holds is history: a new tracker takes only the rows written from now on.
    private void StartWatch()
    {
        _reads = new NewReadTracker();
        if (string.IsNullOrWhiteSpace(FilePath))
        {
            _poller.Stop();
            return;
        }
        _poller.Start(FilePath, PollInterval, OnContentAsync,
            async () => (await _readoutParsers.GetCurrentAsync()).NewFileHeader);
    }

    private void OnReadoutSourceModeChanged()
    {
        OnPropertyChanged(nameof(ShowFile));
        RaiseReadingSummary();
        UpdateActivityStatus();
        // Switched to the station while the finish (or «Чіпи») reads too: the cards stay with it.
        if (_activity is { } own && StationUse.GivesWayTo(own, _activities, ReadoutSource) is { } holder)
        {
            ReadingEnabled = false;
            StationUse.Explain(_toasts, Localization, holder);
        }
    }

    // On the poller's thread.
    private async Task OnContentAsync(string content)
    {
        var reads = _reads;
        if (string.IsNullOrWhiteSpace(content))
        {
            // An empty file has no history: the first chip written to it is already a new read.
            reads.Extract(new ChipReadData());
            return;
        }
        ChipReadData data;
        try
        {
            data = (await _readoutParsers.GetCurrentAsync()).Parse(content);
        }
        catch (ReadoutFormatException)
        {
            return; // half-written; the next tick reads it
        }
        // Marked as seen only once taken back: a chip whose write failed is tried again on the next tick.
        // The failure must not leave this method: the poller would end the watch while the page still says it reads.
        try
        {
            foreach (var number in reads.Peek(data))
                await Dispatcher.UIThread.InvokeAsync(() =>
                    ReadingEnabled && ReferenceEquals(reads, _reads) ? AcceptAsync(number) : Task.CompletedTask);
            reads.Extract(data);
            _failureShown = false;
        }
        catch (Exception) when (!_failureShown)
        {
            _failureShown = true;
            _toasts.Show(Localization.Get("ChipReturn.Failed.Title"), Localization.Get("ChipReturn.Failed.Message"));
        }
        catch (Exception)
        {
            // Said once; tried again on the next tick.
        }
    }

    private bool _failureShown;

    private void UpdateActivityStatus()
    {
        if (_activity is null)
            return;
        _activity.StatusText = ReadoutSource.IsStationMode
            ? Format("Activity.ChipReturn.StatusStation", ReadoutSource.PortShortName)
            : Format("Activity.ChipReturn.Status", Path.GetFileName(FilePath));
    }
}
