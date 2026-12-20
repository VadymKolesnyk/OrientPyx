using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// «Файл → Резервні копії»: this computer's settings of the automatic backups (the folder, the explicit «Увімкнено» switch,
/// the interval, what is kept) and the list of the open competition's copies with «Відновити…» and «Показати у папці».
/// The copying itself is <see cref="AutoBackupService"/>'s; this page only edits its settings (saved 400 ms after a change)
/// and shows what it did. Choosing a folder never switches the copies on; the switch needs a folder.
/// </summary>
public sealed partial class BackupsViewModel : PageViewModelBase
{
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    private readonly AutoBackupService _service;
    private readonly IAppSettingsService _appSettings;
    private readonly ISessionService _session;
    private readonly IBackupFolder _backupFolder;
    private readonly IWorkspaceMode _mode;
    private readonly IBusyService _busy;

    // Filling the fields from the stored settings must not save them back.
    private bool _loading;
    private bool _settingsLoaded;
    private CancellationTokenSource? _saveCts;

    public BackupsViewModel(
        ILocalizationService localization,
        AutoBackupService service,
        IAppSettingsService appSettings,
        ISessionService session,
        IBackupFolder backupFolder,
        IWorkspaceMode mode,
        IBusyService busy,
        ITableLayoutStore layoutStore)
        : base(localization)
    {
        _service = service;
        _appSettings = appSettings;
        _session = session;
        _backupFolder = backupFolder;
        _mode = mode;
        _busy = busy;
        LayoutStore = layoutStore;

        service.Changed += (_, _) => Dispatcher.UIThread.Post(OnServiceChanged);
        service.NavigateToSelfRequested += (_, _) => NavigateToSelfRequested?.Invoke(this, EventArgs.Empty);
        mode.Changed += (_, _) => Dispatcher.UIThread.Post(() => OnPropertyChanged(nameof(IsStation)));
        session.SessionChanged += (_, _) => Dispatcher.UIThread.Post(() => LoadListAsync().Forget());
        localization.PropertyChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(StatusText));
            LoadListAsync().Forget();
        };
    }

    public override string NavKey => "Nav.Backups";
    public override string TitleKey => "Page.Backups.Title";
    public override string TextKey => "Page.Backups.Text";

    // Lucide "archive-restore".
    public override string IconData =>
        "M3 4h18v4H3z M4 8v11a2 2 0 0 0 2 2h12a2 2 0 0 0 2-2V8 M12 17v-6 M9.5 13.5 12 11l2.5 2.5";

    /// <summary>Per-competition table-view store (the list's column order / width).</summary>
    public ITableLayoutStore LayoutStore { get; }

    /// <summary>The top-bar activity's «go to the page».</summary>
    public event EventHandler? NavigateToSelfRequested;

    /// <summary>«Відновити…»: the shell runs the archive import of this file (the conflict window included).</summary>
    public event EventHandler<string>? RestoreRequested;

    // ── This computer's settings (app.db)

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFolder))]
    private string _folder = string.Empty;

    [ObservableProperty]
    private bool _enabled;

    [ObservableProperty]
    private int _intervalMinutes = AutoBackupSettings.DefaultIntervalMinutes;

    [ObservableProperty]
    private int _keepLast = AutoBackupSettings.DefaultKeepLast;

    [ObservableProperty]
    private bool _onDayClose = true;

    [ObservableProperty]
    private bool _onExit = true;

    [ObservableProperty]
    private bool _hourly;

    /// <summary>The switch is available only with a folder.</summary>
    public bool HasFolder => Folder.Trim().Length > 0;

    /// <summary>On a station the copies are the host's data kept on this computer.</summary>
    public bool IsStation => _mode.IsStation;

    // ── State and the list

    [ObservableProperty]
    private string _noticeText = string.Empty;

    [ObservableProperty]
    private bool _isFailing;

    [ObservableProperty]
    private BackupRowViewModel? _selectedBackup;

    public ObservableCollection<BackupRowViewModel> Backups { get; } = [];

    public bool HasBackups => Backups.Count > 0;

    public bool HasSession => _session.CurrentEvent is not null;

    /// <summary>«Вимкнено» / «Увімкнено · остання копія о 14:35» / the problem.</summary>
    public string StatusText => _service.StatusText;

    protected override Task ReloadAsync(CancellationToken cancellationToken = default) => LoadListAsync();

    /// <summary>Reads this computer's settings (once — afterwards the page holds them) and the list of copies.</summary>
    public async Task LoadAsync()
    {
        if (!_settingsLoaded)
        {
            var stored = await _busy.RunAsync(() => _appSettings.GetAutoBackupSettingsAsync());
            _settingsLoaded = true;
            Fill(stored);
        }
        else
        {
            Fill(_service.Settings);
        }
        OnServiceChanged();
        await LoadListAsync();
    }

    private void Fill(AutoBackupSettings stored)
    {
        _loading = true;
        try
        {
            Folder = stored.Folder;
            Enabled = stored.Enabled;
            IntervalMinutes = stored.IntervalMinutes;
            KeepLast = stored.KeepLast;
            OnDayClose = stored.OnDayClose;
            OnExit = stored.OnExit;
            Hourly = stored.Hourly;
        }
        finally
        {
            _loading = false;
        }
    }

    // The service started, stopped, copied or failed (the activity's ⏹ switches it off): follow it.
    private void OnServiceChanged()
    {
        if (_settingsLoaded && !_loading && _saveCts is null && _service.Settings.Enabled != Enabled)
        {
            _loading = true;
            try
            {
                Enabled = _service.Settings.Enabled;
            }
            finally
            {
                _loading = false;
            }
        }
        IsFailing = _service.IsFailing;
        OnPropertyChanged(nameof(StatusText));
        OnPropertyChanged(nameof(HasSession));
        LoadListAsync().Forget();
    }

    // The copies of the open competition in the folder on screen (read off the UI thread).
    private async Task LoadListAsync()
    {
        var identifier = _session.CurrentEvent?.Identifier;
        var settings = Settings();
        IReadOnlyList<BackupFileInfo> files = [];
        if (identifier is not null && settings.HasFolder)
        {
            try
            {
                files = await Task.Run(() => _backupFolder.List(settings.Folder, identifier));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                files = [];
            }
        }

        var selected = SelectedBackup?.File.Path;
        Backups.Clear();
        foreach (var file in files)
            Backups.Add(new BackupRowViewModel(file, Localization));
        SelectedBackup = Backups.FirstOrDefault(b => b.File.Path == selected);
        OnPropertyChanged(nameof(HasBackups));
        OnPropertyChanged(nameof(HasSession));
    }

    partial void OnFolderChanged(string value)
    {
        // A cleared folder switches the copies off (the switch is disabled without a folder); a chosen one never on.
        if (!_loading && value.Trim().Length == 0 && Enabled)
            Enabled = false;
        ScheduleSave();
    }

    partial void OnEnabledChanged(bool value) => ScheduleSave();
    partial void OnIntervalMinutesChanged(int value) => ScheduleSave();
    partial void OnKeepLastChanged(int value) => ScheduleSave();
    partial void OnOnDayCloseChanged(bool value) => ScheduleSave();
    partial void OnOnExitChanged(bool value) => ScheduleSave();
    partial void OnHourlyChanged(bool value) => ScheduleSave();

    [RelayCommand]
    private void IncrementInterval() =>
        IntervalMinutes = Math.Min(AutoBackupSettings.MaxIntervalMinutes, IntervalMinutes + (IntervalMinutes >= 10 ? 5 : 1));

    [RelayCommand]
    private void DecrementInterval() =>
        IntervalMinutes = Math.Max(AutoBackupSettings.MinIntervalMinutes, IntervalMinutes - (IntervalMinutes > 10 ? 5 : 1));

    [RelayCommand]
    private void IncrementKeep() =>
        KeepLast = Math.Min(AutoBackupSettings.MaxKeepLast, KeepLast + (KeepLast >= 20 ? 5 : 1));

    [RelayCommand]
    private void DecrementKeep() =>
        KeepLast = Math.Max(AutoBackupSettings.MinKeepLast, KeepLast - (KeepLast > 20 ? 5 : 1));

    /// <summary>The settings on screen.</summary>
    public AutoBackupSettings Settings() => new AutoBackupSettings
    {
        Enabled = Enabled,
        Folder = Folder,
        IntervalMinutes = IntervalMinutes,
        KeepLast = KeepLast,
        OnDayClose = OnDayClose,
        OnExit = OnExit,
        Hourly = Hourly,
    }.Normalized();

    // Saved (and applied to the running service) a moment after the last change: typing a path must not write app.db per key.
    private void ScheduleSave()
    {
        if (_loading)
            return;
        _saveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _saveCts = cts;
        SaveLaterAsync(cts).Forget();
    }

    private async Task SaveLaterAsync(CancellationTokenSource cts)
    {
        try
        {
            await Task.Delay(SaveDelay, cts.Token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        var settings = Settings();
        await Task.Run(() => _service.ApplyAsync(settings));
        if (ReferenceEquals(_saveCts, cts))
            _saveCts = null;
        OnServiceChanged();
    }

    // ── Actions

    /// <summary>«Зробити копію зараз»: a marked [вручну] copy of the open competition.</summary>
    [RelayCommand]
    private async Task BackupNowAsync()
    {
        var settings = Settings();
        if (!settings.HasFolder || _session.CurrentEvent is null)
        {
            NoticeText = Localization.Get("Backups.Notice.NoFolder");
            return;
        }
        try
        {
            var outcome = await _busy.RunAsync(() => _service.BackupNowAsync(settings));
            NoticeText = outcome is { Created: true }
                ? string.Format(Localization.Get("Backups.Notice.Made"), Path.GetFileName(outcome.Path))
                : string.Empty;
        }
        catch (Exception ex)
        {
            NoticeText = string.Format(Localization.Get("Backups.Notice.Failed"), ex.GetBaseException().Message);
        }
        await LoadListAsync();
    }

    [RelayCommand]
    private void Restore(BackupRowViewModel? row)
    {
        if (row is not null)
            RestoreRequested?.Invoke(this, row.File.Path);
    }

    [RelayCommand]
    private void Reveal(BackupRowViewModel? row)
    {
        if (row is not null)
            FileReveal.TryReveal(row.File.Path);
    }

    [RelayCommand]
    private void OpenFolder()
    {
        var folder = Folder.Trim();
        if (folder.Length == 0)
            return;
        // With copies on the list their own sub-folder, else the chosen folder.
        var identifier = _session.CurrentEvent?.Identifier;
        FileReveal.TryOpenFolder(identifier is not null && HasBackups ? _backupFolder.CompetitionFolder(folder, identifier) : folder);
    }
}
