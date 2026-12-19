using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.AutoExport;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// «Фініш → Автоекспорт»: keeps results.xml / startlist.xml (IOF XML 3.0) fresh in a folder of this computer for
/// LiveResults Client, WinSplits or a site sync — every N seconds and soon after a data change, on an
/// <see cref="OutputRunner"/> with the top-bar activity «Автоекспорт IOF». The folder, files, interval and command are
/// this computer's (app.db, <see cref="AutoExportSettings"/>); the content options are the competition's IOF settings
/// (shown here, edited on «Результати й спліти (IOF XML)»). A run writes the competition and day it was started on.
/// </summary>
public sealed partial class AutoExportViewModel : PageViewModelBase
{
    private const int MaxLogLines = 200;
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IAppSettingsService _appSettings;
    private readonly IAutoExportService _export;
    private readonly IBusyService _busy;
    private readonly IActivityLog _log;
    private readonly OutputRunner _runner;

    // Filling the fields from the stored settings must not save them back.
    private bool _loading;
    private bool _settingsLoaded;
    private bool _syncingDay;
    private CancellationTokenSource? _saveCts;

    // The run in progress (set on start, read by the ticks on the pool).
    private volatile AutoExportRun? _run;
    private int _runDayNumber;
    private int _runIntervalSeconds;

    // What the last tick did, for the status lines (replaced whole by the tick, read on the UI thread).
    private volatile LastTick? _last;

    // A file's «unchanged» goes to the log once after each write of it, not on every tick.
    private readonly HashSet<string> _unchangedLogged = new(StringComparer.OrdinalIgnoreCase);

    public AutoExportViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IAppSettingsService appSettings,
        IAutoExportService export,
        IBackgroundActivityService activities,
        IBusyService busy,
        IActivityLog log,
        IDataChangeBus bus,
        IWorkspaceMode mode)
        : base(localization)
    {
        _editor = editor;
        _session = session;
        _appSettings = appSettings;
        _export = export;
        _busy = busy;
        _log = log;

        // Created before this page's own SessionChanged handler: another competition stops the export first.
        _runner = new OutputRunner(new OutputRunnerOptions
        {
            TitleKey = "Activity.AutoExport.Title",
            LogName = "Auto-export: writing",
            ErrorKey = "AutoExport.Log.Error",
            ErrorRepeatKey = "AutoExport.Log.Error.Repeat",
            RecoveredKey = "AutoExport.Log.Recovered",
            Classify = FailureOf,
            StatusText = ActivityStatus,
            AppendLog = AppendLog,
            OpenSettings = () => NavigateToSelfRequested?.Invoke(this, EventArgs.Empty),
        }, localization, activities, log, session, bus);
        _runner.Stopped += (_, _) => OnStopped();
        _runner.StateChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsPaused));
            UpdateStatus();
        };

        // The content line follows the competition's IOF settings and days (another station may change them).
        ObserveData(bus, session, mode, DataArea.Settings, DataArea.Days);
        _session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() => LoadAsync().Forget());
        localization.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(ResultsLabel));
            OnPropertyChanged(nameof(StartListLabel));
            UpdateStatus();
        };
    }

    public override string NavKey => "Nav.AutoExport";
    public override string TitleKey => "Page.AutoExport.Title";
    public override string TextKey => "Page.AutoExport.Text";

    // Lucide "folder-sync".
    public override string IconData =>
        "M9 20H4a2 2 0 0 1-2-2V5a2 2 0 0 1 2-2h3.9a2 2 0 0 1 1.69.9l.81 1.2a2 2 0 0 0 1.67.9H20a2 2 0 0 1 2 2v.5 " +
        "M12 10v4h4 M12 14l1.535-1.605a5 5 0 0 1 8 1.5 M22 22v-4h-4 M22 18l-1.535 1.605a5 5 0 0 1-8-1.5";

    /// <summary>The top-bar activity's «go to the page».</summary>
    public event EventHandler? NavigateToSelfRequested;

    /// <summary>«змінити» on the content line: open «Результати й спліти (IOF XML)».</summary>
    public event EventHandler? OpenIofSettingsRequested;

    // ── This computer's settings (app.db)

    [ObservableProperty]
    private string _folder = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ResultsLabel), nameof(StartListLabel))]
    private string _prefix = string.Empty;

    [ObservableProperty]
    private bool _writeResults = true;

    [ObservableProperty]
    private bool _writeStartList = true;

    [ObservableProperty]
    private int _intervalSeconds = AutoExportSettings.DefaultIntervalSeconds;

    [ObservableProperty]
    private bool _onChange = true;

    [ObservableProperty]
    private string _commandPath = string.Empty;

    [ObservableProperty]
    private string _commandArguments = string.Empty;

    /// <summary>«results.xml — результати зі сплітами», with the prefix.</summary>
    public string ResultsLabel =>
        string.Format(Localization.Get("AutoExport.Write.Results"), Settings().FileName(IofListKind.ResultList));

    /// <summary>«startlist.xml — стартовий протокол», with the prefix.</summary>
    public string StartListLabel =>
        string.Format(Localization.Get("AutoExport.Write.StartList"), Settings().FileName(IofListKind.StartList));

    // ── The content (the competition's IOF settings)

    [ObservableProperty]
    private string _contentText = string.Empty;

    // ── Days

    public ObservableCollection<DayOption> DayOptions { get; } = [];

    [ObservableProperty]
    private DayOption? _selectedDay;

    public bool ShowDaySelector => DayOptions.Count > 1;

    // ── The run

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStopped), nameof(IsHealthy))]
    private bool _isRunning;

    public bool IsStopped => !IsRunning;

    public bool IsPaused => _runner.IsPaused;

    /// <summary>The line beside «Запустити»: stopped, or the run's day and its last write / check.</summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHealthy))]
    private bool _isFailing;

    /// <summary>Running, and the last write went through (the green dot).</summary>
    public bool IsHealthy => IsRunning && !IsFailing;

    public ObservableCollection<string> LogLines { get; } = [];

    public string LogText => string.Join(Environment.NewLine, LogLines);

    protected override Task ReloadAsync(CancellationToken cancellationToken = default) => LoadContentAsync();

    /// <summary>Reads this computer's settings (once — afterwards the page holds them), the days and the content line.</summary>
    public async Task LoadAsync()
    {
        if (!_settingsLoaded)
        {
            var stored = await _busy.RunAsync(() => _appSettings.GetAutoExportSettingsAsync());
            _settingsLoaded = true;
            _loading = true;
            try
            {
                Folder = stored.Folder;
                Prefix = stored.Prefix;
                WriteResults = stored.WriteResults;
                WriteStartList = stored.WriteStartList;
                IntervalSeconds = stored.IntervalSeconds;
                OnChange = stored.OnChange;
                CommandPath = stored.CommandPath;
                CommandArguments = stored.CommandArguments;
            }
            finally
            {
                _loading = false;
            }
        }
        await LoadContentAsync();
        UpdateStatus();
    }

    // The days (the picker switches the session's day, like the other day pages) and the content line.
    private async Task LoadContentAsync()
    {
        if (_session.CurrentEvent is null)
            return;
        var (days, iof) = await _busy.RunAsync(async () =>
        {
            var d = await _editor.GetDaysAsync();
            var s = await _editor.GetIofExportSettingsAsync();
            return (d, s);
        });

        _syncingDay = true;
        try
        {
            DayOptions.Clear();
            foreach (var day in days.OrderBy(d => d.Number))
                DayOptions.Add(new DayOption(day, Localization));
            var current = _session.CurrentDay?.Number;
            SelectedDay = DayOptions.FirstOrDefault(o => o.Number == current) ?? DayOptions.FirstOrDefault();
        }
        finally
        {
            _syncingDay = false;
        }
        OnPropertyChanged(nameof(ShowDaySelector));

        iof ??= new IofExportSettings();
        ContentText = string.Format(Localization.Get("AutoExport.Content"),
            Localization.Get(iof.Organisation == IofOrganisationSource.Region ? "AutoExport.Content.Region" : "AutoExport.Content.Club"),
            Localization.Get(iof.IncludeBirthDates ? "AutoExport.Content.Yes" : "AutoExport.Content.No"),
            Localization.Get(iof.MultiDay && days.Count > 1 ? "AutoExport.Content.Days" : "AutoExport.Content.OneDay"));
    }

    partial void OnSelectedDayChanged(DayOption? value)
    {
        if (_syncingDay || value?.Day is null || _session.CurrentDay?.Number == value.Number)
            return;
        _busy.RunAsync(() => _session.SetCurrentDayAsync(value.Day)).Forget();
    }

    partial void OnFolderChanged(string value) => ScheduleSave();
    partial void OnPrefixChanged(string value) => ScheduleSave();
    partial void OnWriteResultsChanged(bool value) => ScheduleSave();
    partial void OnWriteStartListChanged(bool value) => ScheduleSave();
    partial void OnIntervalSecondsChanged(int value) => ScheduleSave();
    partial void OnOnChangeChanged(bool value) => ScheduleSave();
    partial void OnCommandPathChanged(string value) => ScheduleSave();
    partial void OnCommandArgumentsChanged(string value) => ScheduleSave();

    [RelayCommand]
    private void IncrementInterval() =>
        IntervalSeconds = Math.Min(AutoExportSettings.MaxIntervalSeconds, IntervalSeconds + Step(IntervalSeconds, up: true));

    [RelayCommand]
    private void DecrementInterval() =>
        IntervalSeconds = Math.Max(AutoExportSettings.MinIntervalSeconds, IntervalSeconds - Step(IntervalSeconds, up: false));

    // 5 s steps up to a minute, then 30 s.
    private static int Step(int value, bool up) => (up ? value >= 60 : value > 60) ? 30 : 5;

    [RelayCommand]
    private void OpenIofSettings() => OpenIofSettingsRequested?.Invoke(this, EventArgs.Empty);

    /// <summary>The settings on screen.</summary>
    public AutoExportSettings Settings() => new AutoExportSettings
    {
        Folder = Folder,
        Prefix = Prefix,
        WriteResults = WriteResults,
        WriteStartList = WriteStartList,
        IntervalSeconds = IntervalSeconds,
        OnChange = OnChange,
        CommandPath = CommandPath,
        CommandArguments = CommandArguments,
    }.Normalized();

    // Saved a moment after the last change (typing a path must not write app.db per key).
    private void ScheduleSave()
    {
        if (_loading)
            return;
        _saveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _saveCts = cts;
        SaveLaterAsync(cts.Token).Forget();
    }

    private async Task SaveLaterAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(SaveDelay, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        await _appSettings.SaveAutoExportSettingsAsync(Settings());
    }

    // ── Start / stop

    [RelayCommand]
    private async Task StartAsync()
    {
        if (IsRunning || _session.CurrentEvent is null)
            return;
        var settings = Settings();
        if (settings.Folder.Length == 0 || !Path.IsPathRooted(settings.Folder))
        {
            AppendLog(Localization.Get("AutoExport.Log.NoFolder"));
            return;
        }
        if (!settings.WriteResults && !settings.WriteStartList)
        {
            AppendLog(Localization.Get("AutoExport.Log.NoFiles"));
            return;
        }
        if (_session.CurrentDay is not { } day)
        {
            AppendLog(Localization.Get("AutoExport.Log.NoDay"));
            return;
        }

        _saveCts?.Cancel();
        await _appSettings.SaveAutoExportSettingsAsync(settings);

        _run = new AutoExportRun(settings, day.Id, Localization.Get("Header.Day"), Localization.Get("IofExport.LegLabel"));
        _runDayNumber = day.Number;
        _runIntervalSeconds = settings.IntervalSeconds;
        _last = null;
        lock (_unchangedLogged)
            _unchangedLogged.Clear();
        IsRunning = true;
        AppendLog(string.Format(Localization.Get("AutoExport.Log.Started"), day.Number, settings.Folder));
        _log.Action($"Auto-export: started (day {day.Number}, every {settings.IntervalSeconds} s{(settings.OnChange ? " and on change" : string.Empty)})");
        _runner.Start(_session.CurrentEvent.FolderPath, TimeSpan.FromSeconds(settings.IntervalSeconds), ExportOnceAsync,
            tickOnChange: settings.OnChange);
        UpdateStatus();
    }

    [RelayCommand]
    private void Stop() => _runner.Stop();

    // Stopped from the page, the top bar or by another competition.
    private void OnStopped()
    {
        _run = null;
        IsRunning = false;
        OnPropertyChanged(nameof(IsPaused));
        AppendLog(Localization.Get("AutoExport.Log.Stopped"));
        _log.Action("Auto-export: stopped");
        UpdateStatus();
    }

    // One tick (a pool thread): write the files, then report what happened.
    private async Task ExportOnceAsync(CancellationToken ct)
    {
        if (_run is not { } run)
            return;
        var result = await _export.ExportAsync(run, ct);
        _runner.ReportSuccess();

        AutoExportFileResult? written = null;
        foreach (var file in result.Files)
        {
            if (file.Outcome == AutoExportFileOutcome.Written)
            {
                written = file;
                lock (_unchangedLogged)
                    _unchangedLogged.Remove(file.FileName);
                AppendLog(string.Format(Localization.Get("AutoExport.Log.Written"), file.FileName, Size(file.Bytes)));
            }
            else
            {
                bool first;
                lock (_unchangedLogged)
                    first = _unchangedLogged.Add(file.FileName);
                if (first)
                    AppendLog(string.Format(Localization.Get("AutoExport.Log.Unchanged"), file.FileName));
            }
        }
        foreach (var command in result.Commands)
            AppendLog(CommandText(command));

        _last = new LastTick(DateTime.Now, written);
        Dispatcher.UIThread.Post(UpdateStatus);
        _runner.RefreshStatus();
    }

    private string CommandText(AutoExportCommandRun run)
    {
        var r = run.Result;
        var text = r.StartError is not null
            ? string.Format(Localization.Get("AutoExport.Log.CommandNotStarted"), r.StartError)
            : r.TimedOut
                ? string.Format(Localization.Get("AutoExport.Log.CommandTimedOut"), (int)AutoExportService.CommandTimeout.TotalSeconds)
                : r.Succeeded
                    ? Localization.Get("AutoExport.Log.CommandOk")
                    : string.Format(Localization.Get("AutoExport.Log.CommandFailed"), r.ExitCode);
        if (run.FilePath is not null)
            text = $"{Path.GetFileName(run.FilePath)}: {text}";
        return !r.Succeeded && r.Output.Length > 0 ? $"{text} — {r.Output}" : text;
    }

    private string Size(long bytes) =>
        string.Format(Localization.Get("AutoExport.Size.Kb"), Math.Max(1, (bytes + 1023) / 1024));

    // ── Status lines

    private void UpdateStatus()
    {
        IsFailing = IsRunning && _runner.ConsecutiveFailures > 0 && !_runner.IsPaused;
        if (!IsRunning)
        {
            StatusText = Localization.Get("AutoExport.Status.Stopped");
            return;
        }
        if (_runner.IsPaused)
        {
            StatusText = string.Format(Localization.Get("AutoExport.Status.Paused"), _runDayNumber);
            return;
        }
        if (IsFailing)
        {
            StatusText = string.Format(Localization.Get("AutoExport.Status.Failing"), _runDayNumber, _runner.ConsecutiveFailures);
            return;
        }
        var status = string.Format(Localization.Get("AutoExport.Status.Running"), _runDayNumber);
        if (_last is { } last)
            status += " · " + (last.Written is { } file
                ? string.Format(Localization.Get("AutoExport.Status.Written"), $"{last.Checked:HH:mm:ss}", file.FileName, Size(file.Bytes))
                : string.Format(Localization.Get("AutoExport.Status.Checked"), $"{last.Checked:HH:mm:ss}"));
        StatusText = status;
    }

    private string ActivityStatus(BackgroundActivityState state, int failures) => state switch
    {
        BackgroundActivityState.Failing => string.Format(Localization.Get("Activity.AutoExport.StatusFailing"), failures),
        BackgroundActivityState.Paused => string.Format(Localization.Get("Activity.AutoExport.StatusPaused"), _runIntervalSeconds),
        _ => string.Format(Localization.Get("Activity.AutoExport.Status"), _runIntervalSeconds,
            _last is { } t ? $"{t.Checked:HH:mm:ss}" : "—"),
    };

    private static (string Key, string Detail) FailureOf(Exception ex) => ex is AutoExportException ae
        ? ($"AutoExport.Log.Error.{ae.Kind}", ae.Detail)
        : ("AutoExport.Log.Error.Unknown", Flatten(ex));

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

    // The last tick's time and the file it wrote (the last one when it wrote both; null = nothing changed).
    private sealed record LastTick(DateTime Checked, AutoExportFileResult? Written);

    // ── The log (any thread)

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
