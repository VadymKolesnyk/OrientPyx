using OrientPyx.DataAccess.Persistence;
using System.IO;
using System.Collections.Concurrent;
using Avalonia.Threading;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.AutoBackup;
using OrientPyx.BusinessLogic.Services.Network;
using OrientPyx.BusinessLogic.Services.Undo;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.Services;

/// <summary>Why a backup could not be made — the end of the localization key <c>AutoBackup.Log.Error.&lt;Kind&gt;</c>.</summary>
public enum AutoBackupFailureKind
{
    FolderUnavailable,
    AccessDenied,
    DiskFull,
    HostUnavailable,
    Unknown,
}

/// <summary>
/// «Файл → Резервні копії»: keeps small «data only» .opyx copies of the competitions this computer works on in the folder
/// of this computer's settings. Runs from the app's start while the settings are on and a folder is chosen (the page only
/// edits them through <see cref="ApplyAsync"/>). A tick every N minutes copies the competitions that had a write since
/// their last copy (<see cref="IDataChangeBus"/>, any origin — a host sees its stations' writes, a station the host's
/// stream); a newly closed day, the exit and «Зробити копію зараз» make marked copies that are never pruned. The one
/// backup is <see cref="AutoBackupEngine"/>'s. Own top-bar <see cref="OutputActivity"/> (pause, stop = switch off, ⚙).
/// Ticks run on the pool outside every undo step.
/// </summary>
public sealed class AutoBackupService
{
    private readonly IAppSettingsService _appSettings;
    private readonly AutoBackupEngine _engine;
    private readonly IEventStore _store;
    private readonly ISessionService _session;
    private readonly IWorkspaceMode _mode;
    private readonly ILocalizationService _localization;
    private readonly IBackgroundActivityService _activities;
    private readonly IActivityLog _log;

    // One backup at a time: a tick, a day-closed copy, «зараз» and the exit copy never overlap.
    private readonly SemaphoreSlim _gate = new(1, 1);

    // The competitions (by the path the store knows them: a folder, on a station the identifier) with a write since their
    // last copy, the ones whose days changed, the closed days last seen, and the ones this run has touched.
    private readonly ConcurrentDictionary<string, byte> _dirty = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _daysChanged = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, HashSet<int>> _lockedDays = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, byte> _touched = new(StringComparer.OrdinalIgnoreCase);

    private AutoBackupSettings _settings = new();
    private bool _loaded;
    private CancellationTokenSource? _loopCts;
    private SemaphoreSlim _wake = new(0, 1);
    private OutputActivity? _activity;
    private volatile bool _paused;
    private int _failures;
    private string? _lastFailureKey;
    private string? _lastSessionPath;
    private DateTime? _lastBackupAt;
    private string? _lastError;
    private bool _exitDone;

    public AutoBackupService(
        IAppSettingsService appSettings,
        AutoBackupEngine engine,
        IEventStore store,
        ISessionService session,
        IDataChangeBus bus,
        IWorkspaceMode mode,
        ILocalizationService localization,
        IBackgroundActivityService activities,
        IActivityLog log)
    {
        _appSettings = appSettings;
        _engine = engine;
        _store = store;
        _session = session;
        _mode = mode;
        _localization = localization;
        _activities = activities;
        _log = log;

        bus.Changed += (_, change) => OnDataChanged(change);
        session.SessionChanged += (_, _) => OnSessionChanged();
        mode.Changed += (_, _) => OnModeChanged();
        localization.PropertyChanged += (_, _) => RefreshActivity();
    }

    /// <summary>The settings in force (as last read or applied).</summary>
    public AutoBackupSettings Settings => _settings;

    public bool IsRunning => _loopCts is not null;

    public bool IsPaused => _paused;

    public bool IsFailing => Volatile.Read(ref _failures) > 0 && !_paused;

    /// <summary>When the last copy was written (null = none since the start).</summary>
    public DateTime? LastBackupAt => _lastBackupAt;

    /// <summary>The reason of the current problem, «reason (detail)»; null while healthy.</summary>
    public string? LastError => _lastError;

    /// <summary>The top-bar activity's «go to the page».</summary>
    public event EventHandler? NavigateToSelfRequested;

    /// <summary>The state, the settings or the last copy changed (any thread — a view model marshals itself).</summary>
    public event EventHandler? Changed;

    /// <summary>The line for the page and the activity: off / on and the last copy / the problem.</summary>
    public string StatusText
    {
        get
        {
            if (!_settings.IsActive)
                return _localization.Get("AutoBackup.State.Off");
            if (_paused)
                return _localization.Get("AutoBackup.State.Paused");
            if (IsFailing)
                return string.Format(_localization.Get("AutoBackup.State.Failing"), _lastError);
            return _lastBackupAt is { } at
                ? string.Format(_localization.Get("AutoBackup.State.OnLast"), $"{at:HH:mm}")
                : _localization.Get("AutoBackup.State.On");
        }
    }

    /// <summary>Reads this computer's settings and starts when switched on (once, after the window is up).</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        _settings = await _appSettings.GetAutoBackupSettingsAsync(cancellationToken);
        _loaded = true;
        Reconcile();
    }

    /// <summary>Saves new settings for this computer and starts, stops or re-times the service to match.</summary>
    public async Task ApplyAsync(AutoBackupSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = settings.Normalized();
        await _appSettings.SaveAutoBackupSettingsAsync(normalized, cancellationToken);
        var wasActive = _settings.IsActive;
        _settings = normalized;
        _loaded = true;
        if (wasActive != normalized.IsActive)
            _log.Action(normalized.IsActive ? $"Auto-backup: switched on (every {normalized.IntervalMinutes} min, keep {normalized.KeepLast})" : "Auto-backup: switched off");
        Reconcile();
    }

    /// <summary>Stops the loop and the activity (the window closes); the settings stay as they are.</summary>
    public void Stop() => StopLoop();

    // ── The exit copy

    /// <summary>
    /// A marked «[вихід]» copy of the competitions of this run, waited for at most <paramref name="cap"/> (a station
    /// downloads it from the host). A failure is logged and never blocks the exit. Called from <c>desktop.Exit</c>.
    /// </summary>
    public void BackupOnExit(TimeSpan cap)
    {
        var settings = _settings;
        if (_exitDone || !_loaded || !settings.IsActive || !settings.OnExit)
            return;
        _exitDone = true;
        StopLoop();
        using var cts = new CancellationTokenSource(cap);
        try
        {
            Task.Run(() => ExitBackupAsync(settings, cts.Token)).Wait(cap + TimeSpan.FromSeconds(1));
        }
        catch (Exception ex)
        {
            _log.Info($"Auto-backup: exit copy not made: {Flatten(ex)}");
        }
    }

    private async Task ExitBackupAsync(AutoBackupSettings settings, CancellationToken ct)
    {
        using var noUndo = UndoScope.Suppress();
        var paths = _touched.Keys.ToList();
        if (_session.CurrentEvent?.FolderPath is { } current && !paths.Contains(current, StringComparer.OrdinalIgnoreCase))
            paths.Add(current);
        await _gate.WaitAsync(ct);
        try
        {
            foreach (var path in paths)
            {
                try
                {
                    var outcome = await _engine.BackupAsync(path, settings, BackupKind.Exit, null, ct);
                    _log.Info(Describe(AutoBackupEngine.IdentifierOf(path), "exit", outcome));
                }
                catch (Exception ex)
                {
                    _log.Info($"Auto-backup: exit copy of {AutoBackupEngine.IdentifierOf(path)} failed: {Flatten(ex)}");
                }
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    // ── «Зробити копію зараз»

    /// <summary>
    /// A marked «[вручну]» copy of the open competition into the settings' folder (whether or not the automatic copies are
    /// on). Throws when it fails; the page shows it. Null when no competition is open.
    /// </summary>
    public Task<BackupOutcome?> BackupNowAsync(AutoBackupSettings settings, CancellationToken cancellationToken = default)
        => BackupNowAsync(settings, BackupKind.Manual, cancellationToken);

    /// <summary>
    /// A marked «[перед очищенням]» copy of the open competition, made whether or not the automatic copies are on: into their
    /// folder, or — with none chosen — into «backups» beside this computer's data. Throws when it fails.
    /// </summary>
    public async Task<BackupOutcome?> BackupBeforeClearAsync(CancellationToken cancellationToken = default)
    {
        var settings = (await _appSettings.GetAutoBackupSettingsAsync(cancellationToken)).Normalized();
        if (!settings.HasFolder)
            settings.Folder = Path.Combine(AppDatabasePaths.BaseDirectory, "backups");
        return await BackupNowAsync(settings, BackupKind.BeforeClear, cancellationToken);
    }

    private async Task<BackupOutcome?> BackupNowAsync(AutoBackupSettings settings, BackupKind kind, CancellationToken cancellationToken)
    {
        var path = _session.CurrentEvent?.FolderPath;
        if (path is null || !settings.HasFolder)
            return null;
        return await Task.Run(async () =>
        {
            using var noUndo = UndoScope.Suppress();
            await _gate.WaitAsync(cancellationToken);
            try
            {
                var outcome = await _engine.BackupAsync(path, settings, kind, null, cancellationToken);
                _log.Action(Describe(AutoBackupEngine.IdentifierOf(path), kind == BackupKind.Manual ? "manual" : "before clearing the read-outs", outcome));
                _touched[path] = 0;
                _lastBackupAt = DateTime.Now;
                return outcome;
            }
            finally
            {
                _gate.Release();
                RaiseChanged();
            }
        }, cancellationToken);
    }

    // ── Starting and stopping

    private void Reconcile()
    {
        if (!_loaded)
            return;
        if (_settings.IsActive)
        {
            if (_loopCts is null)
                StartLoop();
            else
                Wake();
        }
        else
        {
            StopLoop();
        }
        RaiseChanged();
    }

    private void StartLoop()
    {
        var cts = new CancellationTokenSource();
        _loopCts = cts;
        _paused = false;
        Volatile.Write(ref _failures, 0);
        _lastFailureKey = null;
        _lastError = null;
        // The open competition is copied once at the start; a hash equal to the last copy leaves no file.
        NoteSessionCompetition(force: true);
        Dispatcher.UIThread.Post(() =>
        {
            if (_loopCts != cts)
                return;
            _activity = new OutputActivity(_localization, "Activity.AutoBackup.Title", Pause, Resume, StopFromActivity,
                () => NavigateToSelfRequested?.Invoke(this, EventArgs.Empty));
            RefreshActivity();
            _activities.Register(_activity);
        });
        _ = Task.Run(() => LoopAsync(cts.Token));
    }

    private void StopLoop()
    {
        var cts = Interlocked.Exchange(ref _loopCts, null);
        if (cts is null)
            return;
        cts.Cancel();
        _paused = false;
        Dispatcher.UIThread.Post(() =>
        {
            if (_activity is { } activity)
            {
                _activities.Unregister(activity);
                _activity = null;
            }
        });
        RaiseChanged();
    }

    // The activity's ⏹ switches the automatic copies off (the folder stays).
    private void StopFromActivity()
    {
        var current = Settings;
        var off = new AutoBackupSettings
        {
            Enabled = false, Folder = current.Folder, IntervalMinutes = current.IntervalMinutes, KeepLast = current.KeepLast,
            OnDayClose = current.OnDayClose, OnExit = current.OnExit, Hourly = current.Hourly,
        };
        Task.Run(() => ApplyAsync(off)).Forget();
    }

    private void Pause()
    {
        _paused = true;
        RefreshActivity();
        RaiseChanged();
    }

    private void Resume()
    {
        _paused = false;
        RefreshActivity();
        RaiseChanged();
        Wake();
    }

    private void Wake()
    {
        try
        {
            if (_wake.CurrentCount == 0)
                _wake.Release();
        }
        catch (SemaphoreFullException)
        {
            // a wake-up is already pending
        }
    }

    // ── The loop

    private async Task LoopAsync(CancellationToken ct)
    {
        using var noUndo = UndoScope.Suppress();
        var nextTick = DateTime.UtcNow;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var wait = nextTick - DateTime.UtcNow;
                var woke = wait > TimeSpan.Zero && await _wake.WaitAsync(wait, ct);
                if (_paused)
                {
                    nextTick = DateTime.UtcNow.AddSeconds(1);
                    await Task.Delay(TimeSpan.FromSeconds(1), ct);
                    continue;
                }
                if (DateTime.UtcNow >= nextTick)
                {
                    await TickAsync(ct);
                    nextTick = DateTime.UtcNow.AddMinutes(_settings.IntervalMinutes);
                }
                else if (woke)
                {
                    // A closed day (or another setting) asked for a look: soon, in one go for a burst of writes.
                    await Task.Delay(TimeSpan.FromSeconds(1), ct);
                    await CheckClosedDaysAsync(ct);
                    nextTick = Min(nextTick, DateTime.UtcNow.AddMinutes(_settings.IntervalMinutes));
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _log.Error("Auto-backup loop", ex);
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), ct);
                }
                catch (OperationCanceledException)
                {
                    break;
                }
            }
        }
    }

    private static DateTime Min(DateTime a, DateTime b) => a < b ? a : b;

    // The competitions with a write since their copy, then the closed days.
    private async Task TickAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var settings = _settings;
            var failed = false;
            var done = false;
            foreach (var path in _dirty.Keys.ToList())
            {
                ct.ThrowIfCancellationRequested();
                _dirty.TryRemove(path, out _);
                try
                {
                    var outcome = await _engine.BackupAsync(path, settings, BackupKind.Regular, null, ct);
                    _touched[path] = 0;
                    done = true;
                    if (outcome.Created)
                        _lastBackupAt = DateTime.Now;
                    _log.Info(Describe(AutoBackupEngine.IdentifierOf(path), "tick", outcome));
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                {
                    _dirty[path] = 0; // tried again at the next tick
                    failed = true;
                    ReportFailure(ex);
                }
            }

            if (!await CheckClosedDaysCoreAsync(settings, ct))
                failed = true;
            if (done && !failed)
                ReportSuccess();
        }
        finally
        {
            _gate.Release();
            RaiseChanged();
        }
    }

    private async Task CheckClosedDaysAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            await CheckClosedDaysCoreAsync(_settings, ct);
        }
        finally
        {
            _gate.Release();
            RaiseChanged();
        }
    }

    // A day newly closed since it was last seen makes a marked copy at once. The first sight of a competition only records
    // which days are closed already. Returns false when something failed (logged and shown).
    private async Task<bool> CheckClosedDaysCoreAsync(AutoBackupSettings settings, CancellationToken ct)
    {
        var ok = true;
        var paths = _daysChanged.Keys.Concat(_lockedDays.Keys).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var path in paths)
        {
            _daysChanged.TryRemove(path, out _);
            ct.ThrowIfCancellationRequested();
            try
            {
                var days = await _store.GetDaysAsync(path, ct);
                var locked = days.Where(d => d.IsLocked).Select(d => d.Number).ToHashSet();
                if (!_lockedDays.TryGetValue(path, out var seen))
                {
                    _lockedDays[path] = locked;
                    continue;
                }

                var closed = locked.Except(seen).Order().ToList();
                var recorded = new HashSet<int>(seen.Intersect(locked));
                try
                {
                    if (settings.OnDayClose)
                        foreach (var number in closed)
                        {
                            var outcome = await _engine.BackupAsync(path, settings, BackupKind.DayClosed, number, ct);
                            _touched[path] = 0;
                            if (outcome.Created)
                                _lastBackupAt = DateTime.Now;
                            _log.Info(Describe(AutoBackupEngine.IdentifierOf(path), $"day {number} closed", outcome));
                            recorded.Add(number);
                        }
                    else
                        recorded.UnionWith(closed);
                }
                finally
                {
                    _lockedDays[path] = recorded; // a day whose copy failed is met again at the next look
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
            {
                ok = false;
                ReportFailure(ex);
            }
        }
        return ok;
    }

    // ── The bus, the session, the role

    private void OnDataChanged(DataChange change)
    {
        if (_loopCts is null || change.EventFolderPath is not { Length: > 0 } path || path == DataChangeBus.AnyEvent)
            return;
        _dirty[path] = 0;
        if (change.Area is DataArea.Days or DataArea.Any)
        {
            _daysChanged[path] = 0;
            Wake();
        }
    }

    private void OnSessionChanged()
    {
        if (_loopCts is not null)
            NoteSessionCompetition(force: false);
    }

    // A role switch changes what the paths mean (a folder / the host's identifier): start over.
    private void OnModeChanged()
    {
        _dirty.Clear();
        _daysChanged.Clear();
        _lockedDays.Clear();
        _touched.Clear();
        _lastSessionPath = null;
        if (_loopCts is not null)
            NoteSessionCompetition(force: true);
    }

    // The open competition is copied once when the run starts or it is opened, and its closed days are noted.
    private void NoteSessionCompetition(bool force)
    {
        var path = _session.CurrentEvent?.FolderPath;
        if (path is null || (!force && string.Equals(path, _lastSessionPath, StringComparison.OrdinalIgnoreCase)))
            return;
        _lastSessionPath = path;
        _dirty[path] = 0;
        _daysChanged[path] = 0;
        Wake();
    }

    // ── Failures and the activity

    private void ReportSuccess()
    {
        var failed = Interlocked.Exchange(ref _failures, 0);
        if (failed > 0)
        {
            _lastFailureKey = null;
            _lastError = null;
            _log.Info($"Auto-backup recovered after {failed} failed tick(s)");
        }
        RefreshActivity();
    }

    private void ReportFailure(Exception ex)
    {
        Interlocked.Increment(ref _failures);
        var kind = Classify(ex, _mode.IsStation);
        var key = $"AutoBackup.Log.Error.{kind}";
        var detail = Flatten(ex);
        _lastError = $"{_localization.Get(key)} ({detail})";
        if (key != _lastFailureKey)
        {
            _lastFailureKey = key;
            _log.Info($"Auto-backup failed ({kind}): {detail}");
        }
        RefreshActivity();
        RaiseChanged();
    }

    /// <summary>Sorts a failure into the kinds that have their own text.</summary>
    public static AutoBackupFailureKind Classify(Exception ex, bool isStation)
    {
        for (Exception? e = ex; e is not null; e = e.InnerException)
        {
            switch (e)
            {
                case UnauthorizedAccessException:
                    return AutoBackupFailureKind.AccessDenied;
                case DirectoryNotFoundException or DriveNotFoundException:
                    return AutoBackupFailureKind.FolderUnavailable;
                case HttpRequestException or TimeoutException or System.Net.Sockets.SocketException:
                    return AutoBackupFailureKind.HostUnavailable;
                case IOException io when io.HResult is unchecked((int)0x80070070) or unchecked((int)0x80070027) or 28:
                    return AutoBackupFailureKind.DiskFull;
            }
        }
        return isStation && ex is not IOException ? AutoBackupFailureKind.HostUnavailable : AutoBackupFailureKind.Unknown;
    }

    private void RefreshActivity()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RefreshActivity);
            return;
        }
        if (_activity is not { } activity)
            return;
        var failing = IsFailing;
        activity.State = failing ? BackgroundActivityState.Failing : _paused ? BackgroundActivityState.Paused : BackgroundActivityState.Running;
        activity.StatusText = failing
            ? string.Format(_localization.Get("Activity.AutoBackup.StatusFailing"), Volatile.Read(ref _failures))
            : _paused
                ? _localization.Get("Activity.AutoBackup.StatusPaused")
                : _lastBackupAt is { } at
                    ? string.Format(_localization.Get("Activity.AutoBackup.Status"), $"{at:HH:mm}")
                    : _localization.Get("Activity.AutoBackup.StatusNone");
    }

    private void RaiseChanged() => Changed?.Invoke(this, EventArgs.Empty);

    private static string Describe(string identifier, string what, BackupOutcome outcome) => outcome.Created
        ? $"Auto-backup ({what}): {identifier} {Math.Max(1, (outcome.Bytes + 1023) / 1024)} KB in {(int)outcome.Elapsed.TotalMilliseconds} ms"
          + (outcome.Pruned > 0 ? $", {outcome.Pruned} old removed" : string.Empty)
        : $"Auto-backup ({what}): {identifier} unchanged";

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
}
