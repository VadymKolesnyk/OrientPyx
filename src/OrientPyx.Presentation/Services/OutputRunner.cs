using Avalonia.Threading;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Services.Undo;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.Services;

/// <summary>What a background output is called and how it reports — the settings of an <see cref="OutputRunner"/>.</summary>
public sealed class OutputRunnerOptions
{
    /// <summary>The activity's title in the top-bar block (a localization key).</summary>
    public required string TitleKey { get; init; }

    /// <summary>The start of its activity-log lines, e.g. «Online results: publishing» → «… failed (NoDns): …»,
    /// «… recovered after 3 failed tick(s)».</summary>
    public required string LogName { get; init; }

    /// <summary>The page-log line of a new problem; {0} = «reason (detail)».</summary>
    public required string ErrorKey { get; init; }

    /// <summary>The page-log line of the same problem again; {0} = the failed ticks in a row.</summary>
    public required string ErrorRepeatKey { get; init; }

    /// <summary>The page-log line of the recovery; {0} = the failed ticks before it.</summary>
    public required string RecoveredKey { get; init; }

    /// <summary>A failure as the localization key of its reason and its technical detail; the key tells problems apart
    /// (the same key again = the same problem, logged once).</summary>
    public required Func<Exception, (string Key, string Detail)> Classify { get; init; }

    /// <summary>The activity's status line for its state and the failed ticks in a row (UI thread).</summary>
    public required Func<BackgroundActivityState, int, string> StatusText { get; init; }

    /// <summary>Adds a line to the page's own log; called from any thread.</summary>
    public required Action<string> AppendLog { get; init; }

    /// <summary>The activity's «go to the page».</summary>
    public Action? OpenSettings { get; init; }

    /// <summary>A tick asked for by a data change waits this long first, so a burst of writes (a read-out import, a
    /// station's batch) gives one tick.</summary>
    public TimeSpan ChangeDelay { get; init; } = TimeSpan.FromSeconds(1);
}

/// <summary>
/// The loop of a background output (online results now; the auto-export and MOP next): a tick on start, then every
/// interval — and, when asked, soon after a data change of the run's competition (coalesced; the interval stays as the
/// fallback). It owns the run's top-bar activity (<see cref="OutputActivity"/>: Running / Paused / Failing), pause and
/// stop, runs the ticks on the thread pool outside every undo step (<see cref="UndoScope.Suppress"/>), writes a failure
/// to the activity log once per problem plus the recovery, and stops by itself when another competition is opened
/// (another day does not stop it — the output keeps the day it was started on). A tick reports its success with
/// <see cref="ReportSuccess"/>; an exception it throws is the failure.
/// </summary>
public sealed class OutputRunner
{
    private readonly OutputRunnerOptions _options;
    private readonly ILocalizationService _localization;
    private readonly IBackgroundActivityService _activities;
    private readonly IActivityLog _log;

    // The run in progress; null when stopped. Read by the change bus on its own thread.
    private volatile Run? _run;
    private OutputActivity? _activity;
    private volatile bool _paused;
    private int _failures;
    private string? _lastFailureKey;

    public OutputRunner(
        OutputRunnerOptions options,
        ILocalizationService localization,
        IBackgroundActivityService activities,
        IActivityLog log,
        ISessionService session,
        IDataChangeBus bus)
    {
        _options = options;
        _localization = localization;
        _activities = activities;
        _log = log;

        // Another competition stops the output; another day or a refreshed summary of the same one does not.
        // SessionChanged may come on a pool thread.
        session.SessionChanged += (_, _) => OnUi(() =>
        {
            if (_run is { } run && !string.Equals(run.EventFolderPath, session.CurrentEvent?.FolderPath, StringComparison.Ordinal))
                Stop();
        });
        bus.Changed += (_, change) => _run?.Changed(change);
    }

    /// <summary>True from <see cref="Start"/> to <see cref="Stop"/>.</summary>
    public bool IsRunning => _run is not null;

    /// <summary>True while paused (by the activity or the page).</summary>
    public bool IsPaused => _paused;

    /// <summary>The failed ticks in a row (0 while healthy).</summary>
    public int ConsecutiveFailures => Volatile.Read(ref _failures);

    /// <summary>The competition of the run in progress; null when stopped.</summary>
    public string? EventFolderPath => _run?.EventFolderPath;

    /// <summary>Raised on the UI thread after the output stopped — by the page, the activity's «Зупинити» or another
    /// competition. The owner does its own bookkeeping here.</summary>
    public event EventHandler? Stopped;

    /// <summary>Raised on the UI thread when the run's state shown in the top bar changed (pause, failing, recovered).</summary>
    public event EventHandler? StateChanged;

    /// <summary>
    /// Starts the output for the competition <paramref name="eventFolderPath"/>: the activity appears and
    /// <paramref name="tick"/> runs now and then every <paramref name="interval"/>, and with
    /// <paramref name="tickOnChange"/> also <see cref="OutputRunnerOptions.ChangeDelay"/> after a data change of that
    /// competition. Call on the UI thread; no-op while running.
    /// </summary>
    public void Start(string eventFolderPath, TimeSpan interval, Func<CancellationToken, Task> tick, bool tickOnChange = false)
    {
        ArgumentNullException.ThrowIfNull(tick);
        if (_run is not null)
            return;

        _paused = false;
        Volatile.Write(ref _failures, 0);
        _lastFailureKey = null;
        var run = new Run(eventFolderPath, interval, tickOnChange);
        _run = run;
        _activity = new OutputActivity(_localization, _options.TitleKey, Pause, Resume, Stop,
            () => _options.OpenSettings?.Invoke());
        RefreshStatus();
        _activities.Register(_activity);
        _ = Task.Run(() => LoopAsync(run, tick));
    }

    /// <summary>Stops the output (no-op when stopped): the loop ends at its next await, the activity goes.</summary>
    public void Stop()
    {
        if (_run is not { } run)
            return;
        _run = null;
        run.Cancel();
        _paused = false;
        if (_activity is { } activity)
        {
            _activities.Unregister(activity);
            _activity = null;
        }
        Stopped?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Pauses the ticks (the loop keeps its rhythm and skips them).</summary>
    public void Pause()
    {
        if (_run is null || _paused)
            return;
        _paused = true;
        RefreshStatus();
    }

    /// <summary>Resumes the ticks from the next interval.</summary>
    public void Resume()
    {
        if (_run is null || !_paused)
            return;
        _paused = false;
        RefreshStatus();
    }

    /// <summary>A tick soon (after <see cref="OutputRunnerOptions.ChangeDelay"/>) instead of at the end of the interval —
    /// e.g. «Надіслати все заново». No-op when stopped; a paused run still skips it.</summary>
    public void Wake() => _run?.Wake();

    /// <summary>
    /// A tick's output got through: after failed ticks, logs the recovery (page and activity log) and clears the
    /// problem; then refreshes the activity. Called by the tick itself, at the point it counts as delivered.
    /// </summary>
    public void ReportSuccess()
    {
        var failed = Interlocked.Exchange(ref _failures, 0);
        if (failed > 0)
        {
            _lastFailureKey = null;
            _options.AppendLog(string.Format(_localization.Get(_options.RecoveredKey), failed));
            _log.Info($"{_options.LogName} recovered after {failed} failed tick(s)");
        }
        RefreshStatus();
    }

    /// <summary>«reason (detail)» of a failure, as its log line says it — for the page's own one-off actions.</summary>
    public string Describe(Exception ex)
    {
        var (key, detail) = _options.Classify(ex);
        return $"{_localization.Get(key)} ({detail})";
    }

    /// <summary>
    /// Re-applies the activity's state and status line: Failing (red) while ticks fail and not paused, else Paused or
    /// Running. Safe from any thread — the activity backs top-bar visuals, so it is set on the UI thread.
    /// </summary>
    public void RefreshStatus()
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(RefreshStatus);
            return;
        }
        if (_activity is not { } activity)
            return;

        var failures = ConsecutiveFailures;
        var state = failures > 0 && !_paused
            ? BackgroundActivityState.Failing
            : _paused ? BackgroundActivityState.Paused : BackgroundActivityState.Running;
        activity.State = state;
        activity.StatusText = _options.StatusText(state, state == BackgroundActivityState.Failing ? failures : 0);
        StateChanged?.Invoke(this, EventArgs.Empty);
    }

    // Runs on a pool thread until the run is cancelled.
    private async Task LoopAsync(Run run, Func<CancellationToken, Task> tick)
    {
        // A background process never joins the undo step of the action that started it.
        using var noUndo = UndoScope.Suppress();
        var ct = run.Token;
        while (!ct.IsCancellationRequested)
        {
            if (!_paused)
            {
                try
                {
                    await tick(ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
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
                await run.WaitAsync(_options.ChangeDelay);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void ReportFailure(Exception ex)
    {
        var failures = Interlocked.Increment(ref _failures);
        var (key, detail) = _options.Classify(ex);

        if (key != _lastFailureKey)
        {
            // First time this problem — spelled out, with the technical detail. The activity log gets it too (once per
            // problem): the page's log is gone when the app closes, and «did the output work?» is answered from events/logs.
            _lastFailureKey = key;
            _log.Info($"{_options.LogName} failed ({key[(key.LastIndexOf('.') + 1)..]}): {detail}");
            _options.AppendLog(string.Format(_localization.Get(_options.ErrorKey), $"{_localization.Get(key)} ({detail})"));
        }
        else
        {
            _options.AppendLog(string.Format(_localization.Get(_options.ErrorRepeatKey), failures));
        }

        RefreshStatus();
    }

    private static void OnUi(Action action)
    {
        if (Dispatcher.UIThread.CheckAccess())
            action();
        else
            Dispatcher.UIThread.Post(action);
    }

    // One start-to-stop of the output: its competition, rhythm and the wake-up a data change gives.
    private sealed class Run(string eventFolderPath, TimeSpan interval, bool tickOnChange)
    {
        private readonly CancellationTokenSource _cts = new();

        // At most one pending wake-up: changes while a tick runs or while waiting fold into one.
        private readonly SemaphoreSlim _wake = new(0, 1);

        public string EventFolderPath { get; } = eventFolderPath;

        public CancellationToken Token => _cts.Token;

        public void Cancel() => _cts.Cancel();

        // A data change of this run's competition (any origin — this machine's own writes count) asks for a tick.
        public void Changed(DataChange change)
        {
            if (tickOnChange && string.Equals(change.EventFolderPath, EventFolderPath, StringComparison.Ordinal))
                Wake();
        }

        // Ends the current wait (one pending wake-up at most).
        public void Wake()
        {
            if (_cts.IsCancellationRequested)
                return;
            try
            {
                if (_wake.CurrentCount == 0)
                    _wake.Release();
            }
            catch (SemaphoreFullException)
            {
                // Another change got there first: one tick covers both.
            }
        }

        // Until the interval runs out, or — on a change — the settle delay after it; then the pending wake-up is spent.
        public async Task WaitAsync(TimeSpan changeDelay)
        {
            if (await _wake.WaitAsync(interval, _cts.Token) && changeDelay > TimeSpan.Zero)
                await Task.Delay(changeDelay, _cts.Token);
            _wake.Wait(0);
        }
    }
}
