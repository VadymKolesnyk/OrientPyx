using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Network;
using OrientPyx.BusinessLogic.Services.Undo;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Ui;

/// <summary>
/// <see cref="OutputRunner"/>, the loop of the background outputs (plan stage 0.2): a tick on start and every interval,
/// a tick soon after a change of the run's competition (coalesced), pause, one log line per problem plus the recovery,
/// the top-bar state, no undo step, and the stop when another competition is opened. Runs on the headless app's UI
/// thread (the activity is UI state); the session, log and activity list are stand-ins.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class OutputRunnerTests
{
    private const string EventA = "events/output-a";
    private const string EventB = "events/output-b";

    private readonly HeadlessApp _app;

    public OutputRunnerTests(HeadlessApp app) => _app = app;

    private static ILocalizationService Localization => TestEnvironment.Instance.Services.GetRequiredService<ILocalizationService>();

    [Fact]
    public async Task Interval_TicksOnStartThenEveryInterval_AndStopRemovesTheActivity()
    {
        var rig = new Rig();
        var ticks = 0;
        Guid? undoStep = Guid.Empty;
        var stopped = 0;
        rig.Runner.Stopped += (_, _) => stopped++;
        await _app.OnUiAsync(() =>
        {
            // Started inside an undo step: the ticks must not join it.
            using (UndoScope.Enter(Guid.NewGuid()))
                rig.Runner.Start(EventA, TimeSpan.FromMilliseconds(80), _ =>
                {
                    undoStep = UndoScope.Current;
                    Interlocked.Increment(ref ticks);
                    rig.Runner.ReportSuccess();
                    return Task.CompletedTask;
                });
        });
        var activity = Assert.IsType<OutputActivity>(Assert.Single(rig.Activities.Items));
        Assert.Equal(Localization.Get("Activity.OnlineResults.Title"), activity.Title);

        await WaitAsync(() => Volatile.Read(ref ticks) >= 3, "three ticks");
        Assert.Null(undoStep);
        await _app.WaitUntilAsync(() => activity.State == BackgroundActivityState.Running && activity.StatusText == "Running 0");

        await _app.OnUiAsync(() => rig.Runner.Stop());
        Assert.Equal(1, stopped);
        Assert.False(rig.Runner.IsRunning);
        Assert.Empty(rig.Activities.Items);
        var after = Volatile.Read(ref ticks);
        await Task.Delay(300);
        Assert.InRange(Volatile.Read(ref ticks), after, after + 1); // at most the tick already under way
        await _app.OnUiAsync(() => rig.Runner.Stop()); // a second stop is a no-op
        Assert.Equal(1, stopped);
    }

    [Fact]
    public async Task Change_OfTheRunsCompetitionTicksSoon_ABurstGivesOneTick()
    {
        var rig = new Rig();
        var ticks = 0;
        await _app.OnUiAsync(() => rig.Runner.Start(EventA, TimeSpan.FromHours(1), _ =>
        {
            Interlocked.Increment(ref ticks);
            return Task.CompletedTask;
        }, tickOnChange: true));
        try
        {
            await WaitAsync(() => Volatile.Read(ref ticks) == 1, "the first tick");

            rig.Bus.Publish(EventB, DataArea.Readouts, "test"); // another competition
            await Task.Delay(400);
            Assert.Equal(1, Volatile.Read(ref ticks));

            for (var i = 0; i < 5; i++)
                rig.Bus.Publish(EventA, DataArea.Readouts, "test");
            await WaitAsync(() => Volatile.Read(ref ticks) == 2, "a tick after the change");
            await Task.Delay(400);
            Assert.Equal(2, Volatile.Read(ref ticks));
        }
        finally
        {
            await _app.OnUiAsync(() => rig.Runner.Stop());
        }

        // Without tickOnChange a change waits for the interval.
        var quiet = new Rig();
        var quietTicks = 0;
        await _app.OnUiAsync(() => quiet.Runner.Start(EventA, TimeSpan.FromHours(1), _ =>
        {
            Interlocked.Increment(ref quietTicks);
            return Task.CompletedTask;
        }));
        try
        {
            await WaitAsync(() => Volatile.Read(ref quietTicks) == 1, "the first tick");
            quiet.Bus.Publish(EventA, DataArea.Readouts, "test");
            await Task.Delay(400);
            Assert.Equal(1, Volatile.Read(ref quietTicks));
        }
        finally
        {
            await _app.OnUiAsync(() => quiet.Runner.Stop());
        }
    }

    [Fact]
    public async Task Pause_SkipsTheTicksUntilResumed()
    {
        var rig = new Rig();
        var ticks = 0;
        await _app.OnUiAsync(() => rig.Runner.Start(EventA, TimeSpan.FromMilliseconds(50), _ =>
        {
            Interlocked.Increment(ref ticks);
            return Task.CompletedTask;
        }));
        try
        {
            var activity = Assert.IsType<OutputActivity>(Assert.Single(rig.Activities.Items));
            await WaitAsync(() => Volatile.Read(ref ticks) >= 2, "two ticks");

            // The top-bar button pauses.
            await _app.OnUiAsync(() => activity.TogglePauseCommand.Execute(null));
            Assert.True(rig.Runner.IsPaused);
            await _app.WaitUntilAsync(() => activity.State == BackgroundActivityState.Paused && activity.StatusText == "Paused 0");
            await Task.Delay(150);
            var paused = Volatile.Read(ref ticks);
            await Task.Delay(400);
            Assert.Equal(paused, Volatile.Read(ref ticks));

            await _app.OnUiAsync(() => activity.TogglePauseCommand.Execute(null));
            Assert.False(rig.Runner.IsPaused);
            await WaitAsync(() => Volatile.Read(ref ticks) > paused, "a tick after resuming");
            await _app.WaitUntilAsync(() => activity.State == BackgroundActivityState.Running);
        }
        finally
        {
            await _app.OnUiAsync(() => rig.Runner.Stop());
        }
    }

    [Fact]
    public async Task Failures_AreLoggedOncePerProblem_ThenTheRecovery()
    {
        var rig = new Rig();
        var gate = new SemaphoreSlim(0);
        var ticks = 0;
        await _app.OnUiAsync(() => rig.Runner.Start(EventA, TimeSpan.FromMilliseconds(10), async ct =>
        {
            await gate.WaitAsync(ct);
            var n = Interlocked.Increment(ref ticks);
            if (n <= 3)
                throw new PublishException(PublishFailureKind.NoDns, "host not found");
            if (n == 4)
                throw new PublishException(PublishFailureKind.Timeout, "slow");
            rig.Runner.ReportSuccess();
        }));
        try
        {
            var activity = Assert.IsType<OutputActivity>(Assert.Single(rig.Activities.Items));
            gate.Release();
            await WaitAsync(() => rig.PageLog.Count == 1, "the first failure");
            await _app.WaitUntilAsync(() => activity.State == BackgroundActivityState.Failing && activity.StatusText == "Failing 1");
            Assert.Equal(1, rig.Runner.ConsecutiveFailures);

            gate.Release(3);
            await WaitAsync(() => rig.PageLog.Count == 4, "three more failures");
            gate.Release();
            await WaitAsync(() => rig.PageLog.Count == 5, "the recovery");
            await _app.WaitUntilAsync(() => activity.State == BackgroundActivityState.Running);
            Assert.Equal(0, rig.Runner.ConsecutiveFailures);

            string L(string key) => Localization.Get(key);
            Assert.Equal(
            [
                string.Format(L("OnlineResults.Log.Error"), $"{L("OnlineResults.Log.Error.NoDns")} (host not found)"),
                string.Format(L("OnlineResults.Log.Error.Repeat"), 2),
                string.Format(L("OnlineResults.Log.Error.Repeat"), 3),
                string.Format(L("OnlineResults.Log.Error"), $"{L("OnlineResults.Log.Error.Timeout")} (slow)"),
                string.Format(L("OnlineResults.Log.Recovered"), 4),
            ], rig.PageLog.ToArray());
            Assert.Equal(
            [
                "Test output: writing failed (NoDns): host not found",
                "Test output: writing failed (Timeout): slow",
                "Test output: writing recovered after 4 failed tick(s)",
            ], rig.Log.Lines.ToArray());
            Assert.Equal($"{L("OnlineResults.Log.Error.Timeout")} (slow)",
                rig.Runner.Describe(new PublishException(PublishFailureKind.Timeout, "slow")));
        }
        finally
        {
            await _app.OnUiAsync(() => rig.Runner.Stop());
        }
    }

    [Fact]
    public async Task AnotherCompetition_StopsTheOutput_AnotherDayDoesNot()
    {
        var rig = new Rig();
        var stopped = 0;
        rig.Runner.Stopped += (_, _) => stopped++;
        await _app.OnUiAsync(() => rig.Runner.Start(EventA, TimeSpan.FromHours(1), _ => Task.CompletedTask));

        rig.Session.CurrentDay = new EventDay { Number = 2 };
        rig.Session.Raise(); // a day change (from a pool thread, as SessionService may)
        await Task.Delay(300);
        await _app.OnUiAsync(() => { });
        Assert.True(rig.Runner.IsRunning);
        Assert.Equal(EventA, rig.Runner.EventFolderPath);

        rig.Session.CurrentEvent = new EventSummary { FolderPath = EventB };
        rig.Session.Raise();
        await _app.WaitUntilAsync(() => !rig.Runner.IsRunning, what: "stopped by another competition");
        Assert.Equal(1, stopped);
        Assert.Empty(rig.Activities.Items);
        Assert.Null(rig.Runner.EventFolderPath);
    }

    private static async Task WaitAsync(Func<bool> condition, string what)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(15);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
                throw new TimeoutException($"Condition not met in time: {what}");
            await Task.Delay(20);
        }
    }

    // A runner over stand-ins: its own bus, session (competition A open), activity list, activity log and page log.
    private sealed class Rig
    {
        public Rig()
        {
            Runner = new OutputRunner(new OutputRunnerOptions
            {
                TitleKey = "Activity.OnlineResults.Title",
                LogName = "Test output: writing",
                ErrorKey = "OnlineResults.Log.Error",
                ErrorRepeatKey = "OnlineResults.Log.Error.Repeat",
                RecoveredKey = "OnlineResults.Log.Recovered",
                Classify = ex => ex is PublishException pe
                    ? ($"OnlineResults.Log.Error.{pe.Kind}", pe.Detail)
                    : ("OnlineResults.Log.Error.Unknown", ex.Message),
                StatusText = (state, failures) => $"{state} {failures}",
                AppendLog = PageLog.Enqueue,
                ChangeDelay = TimeSpan.FromMilliseconds(50),
            }, Localization, Activities, Log, Session, Bus);
        }

        public FakeSession Session { get; } = new() { CurrentEvent = new EventSummary { FolderPath = EventA } };
        public DataChangeBus Bus { get; } = new();
        public FakeActivities Activities { get; } = new();
        public FakeLog Log { get; } = new();
        public ConcurrentQueue<string> PageLog { get; } = new();
        public OutputRunner Runner { get; }
    }

    private sealed class FakeSession : ISessionService
    {
        public EventSummary? CurrentEvent { get; set; }
        public EventDay? CurrentDay { get; set; }
        public bool HasSelection => CurrentEvent is not null;
        public bool IsCurrentDayLocked => false;
        public event EventHandler? SessionChanged;

        public void Raise() => Task.Run(() => SessionChanged?.Invoke(this, EventArgs.Empty)).Wait();

        public Task SelectAsync(EventSummary competition, EventDay day, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task SetCurrentDayAsync(EventDay day, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void UpdateCurrentEvent(EventSummary competition) { }
        public Task RenameCurrentEventAsync(EventSummary competition, CancellationToken cancellationToken = default) => Task.CompletedTask;
        public void UpdateCurrentDay(EventDay day) { }
        public void Clear() { }
        public Task<bool> TryRestoreLastAsync(CancellationToken cancellationToken = default) => Task.FromResult(false);
    }

    private sealed class FakeActivities : IBackgroundActivityService
    {
        private readonly ObservableCollection<IBackgroundActivity> _items = [];
        private readonly object _lock = new();

        public FakeActivities() => Activities = new ReadOnlyObservableCollection<IBackgroundActivity>(_items);

        public IReadOnlyList<IBackgroundActivity> Items
        {
            get { lock (_lock) return _items.ToList(); }
        }

        public ReadOnlyObservableCollection<IBackgroundActivity> Activities { get; }
        public int ActiveCount => Items.Count;
        public bool IsAnyActive => ActiveCount > 0;
        public bool HasAnyProblem => Items.Any(a => a.HasProblem);
        public event PropertyChangedEventHandler? PropertyChanged;

        public void Register(IBackgroundActivity activity)
        {
            lock (_lock)
                if (!_items.Contains(activity))
                    _items.Add(activity);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActiveCount)));
        }

        public void Unregister(IBackgroundActivity activity)
        {
            lock (_lock)
                _items.Remove(activity);
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ActiveCount)));
        }
    }

    private sealed class FakeLog : IActivityLog
    {
        public ConcurrentQueue<string> Lines { get; } = new();
        public void Action(string message) { }
        public void Info(string message) => Lines.Enqueue(message);
        public void Error(string context, Exception exception) => Lines.Enqueue($"{context}: {exception.Message}");
        public void UseEventFolder(string eventFolderPath) { }
        public void UseSharedFolder() { }
        public string LogFilePath => string.Empty;
    }
}
