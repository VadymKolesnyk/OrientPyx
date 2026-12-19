using System.Collections.ObjectModel;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mop;
using OrientPyx.BusinessLogic.Services.Mop;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>A MOP server of the «Сервер» list.</summary>
public sealed record MopServerOption(MopServer Server, string Label);

/// <summary>A choice of the runner's <c>org</c>: club or region.</summary>
public sealed record MopOrganisationOption(IofOrganisationSource Source, string Label);

/// <summary>
/// The «MOP (MeOS Protocol)» tab of «Онлайн-результати»: live results straight to a MOP server («Свій сервер», the
/// default — event-o.tech and others), OResults, liveresultat.orientering.se (through MeOS's
/// bridge) or any MOP 2.0 server, every N seconds and soon after a change, on an <see cref="OutputRunner"/> with the
/// top-bar activity «Онлайн MOP». The server, interval and options are this computer's (app.db,
/// <see cref="MopConnectionSettings"/>); the competition's id, password and organisation are the competition's
/// (event.db, <see cref="MopCompetitionSettings"/>). A run sends the competition and day it was started on, through one
/// <see cref="MopPublisher"/> (it remembers what the server has). Any machine may run it — the help says: one machine only.
/// </summary>
public sealed partial class MopViewModel : ObservableObject
{
    private const int MaxLogLines = 200;
    private static readonly TimeSpan SaveDelay = TimeSpan.FromMilliseconds(400);

    private readonly ICompetitionEditorService _editor;
    private readonly ISessionService _session;
    private readonly IAppSettingsService _appSettings;
    private readonly IMopUploader _uploader;
    private readonly IBusyService _busy;
    private readonly IActivityLog _log;
    private readonly OutputRunner _runner;

    // Filling the fields from the stored settings must not save them back.
    private bool _loading;
    private bool _machineLoaded;
    private CancellationTokenSource? _machineSaveCts;
    private CancellationTokenSource? _competitionSaveCts;

    // The competition the fields of «Ці змагання на сервері» were read from: a save never lands in another one.
    private string? _competitionFolder;

    // The run in progress (set on start, read by the ticks on the pool).
    private volatile MopRun? _run;
    private bool _zipNoted;
    private bool _firstSendLogged;

    // What the last tick knew, for the status lines (replaced whole by the tick, read on the UI thread).
    private volatile LastSend? _last;

    public MopViewModel(
        ILocalizationService localization,
        ICompetitionEditorService editor,
        ISessionService session,
        IAppSettingsService appSettings,
        IMopUploader uploader,
        IBackgroundActivityService activities,
        IBusyService busy,
        IActivityLog log,
        IDataChangeBus bus)
    {
        Localization = localization;
        _editor = editor;
        _session = session;
        _appSettings = appSettings;
        _uploader = uploader;
        _busy = busy;
        _log = log;

        // Another competition stops the run (the runner); the page then reloads this tab with the new one's settings.
        _runner = new OutputRunner(new OutputRunnerOptions
        {
            TitleKey = "Activity.Mop.Title",
            LogName = "MOP: sending",
            ErrorKey = "Mop.Log.Error",
            ErrorRepeatKey = "Mop.Log.Error.Repeat",
            RecoveredKey = "Mop.Log.Recovered",
            Classify = FailureOf,
            StatusText = ActivityStatus,
            AppendLog = AppendLog,
            OpenSettings = () => OpenRequested?.Invoke(this, EventArgs.Empty),
        }, localization, activities, log, session, bus);
        _runner.Stopped += (_, _) => OnStopped();
        _runner.StateChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(IsPaused));
            UpdateStatus();
        };

        localization.PropertyChanged += (_, _) =>
        {
            RebuildOptions();
            OnPropertyChanged(nameof(ServerHint));
            UpdateStatus();
        };
        RebuildOptions();
        UpdateStatus();
    }

    public ILocalizationService Localization { get; }

    /// <summary>The top-bar activity's «go to the page»: the page shows this tab.</summary>
    public event EventHandler? OpenRequested;

    // ── This computer (app.db)

    public ObservableCollection<MopServerOption> ServerOptions { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Url), nameof(IsCustomServer), nameof(ServerHint))]
    private MopServerOption? _selectedServer;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Url))]
    private string _customUrl = string.Empty;

    [ObservableProperty]
    private bool _compress = true;

    [ObservableProperty]
    private bool _splitsAfterReadout = true;

    [ObservableProperty]
    private bool _previousDays;

    [ObservableProperty]
    private int _intervalSeconds = MopConnectionSettings.DefaultIntervalSeconds;

    [ObservableProperty]
    private bool _onChange = true;

    private MopServer Server => SelectedServer?.Server ?? MopServer.Custom;

    /// <summary>True for «Свій сервер»: the address is typed by hand.</summary>
    public bool IsCustomServer => Server == MopServer.Custom;

    /// <summary>The address: the preset's (read-only), or the one typed for «Свій сервер».</summary>
    public string Url
    {
        get => MopConnectionSettings.UrlOf(Server, CustomUrl);
        set
        {
            if (IsCustomServer)
                CustomUrl = value ?? string.Empty;
        }
    }

    /// <summary>What the chosen server needs (where the id and password come from).</summary>
    public string ServerHint => Localization.Get($"Mop.Hint.{Server}");

    // ── The competition on the server (event.db)

    [ObservableProperty]
    private string _competitionId = string.Empty;

    [ObservableProperty]
    private string _password = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordChar))]
    private bool _revealPassword;

    /// <summary>'\0' shows the password; '•' masks it.</summary>
    public char PasswordChar => RevealPassword ? '\0' : '•';

    public ObservableCollection<MopOrganisationOption> OrganisationOptions { get; } = [];

    [ObservableProperty]
    private MopOrganisationOption? _selectedOrganisation;

    // ── The run

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsStopped), nameof(IsHealthy))]
    private bool _isRunning;

    public bool IsStopped => !IsRunning;

    public bool IsPaused => _runner.IsPaused;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsHealthy))]
    private bool _isFailing;

    /// <summary>Running, and the last send went through (the green dot).</summary>
    public bool IsHealthy => IsRunning && !IsFailing;

    /// <summary>The line beside the buttons: stopped, or the run's day and what the server holds.</summary>
    [ObservableProperty]
    private string _statusText = string.Empty;

    public ObservableCollection<string> LogLines { get; } = [];

    public string LogText => string.Join(Environment.NewLine, LogLines);

    /// <summary>
    /// Reads this computer's settings (once — afterwards the tab holds them) and the open competition's id, password and
    /// organisation (the IOF export's organisation when none is stored).
    /// </summary>
    public async Task LoadAsync()
    {
        if (!_machineLoaded)
        {
            var stored = await _busy.RunAsync(() => _appSettings.GetMopConnectionSettingsAsync());
            _machineLoaded = true;
            _loading = true;
            try
            {
                SelectedServer = ServerOptions.FirstOrDefault(o => o.Server == stored.Server) ?? ServerOptions[0];
                CustomUrl = stored.CustomUrl;
                Compress = stored.Compress;
                SplitsAfterReadout = stored.SplitsAfterReadout;
                PreviousDays = stored.PreviousDays;
                IntervalSeconds = stored.IntervalSeconds;
                OnChange = stored.OnChange;
            }
            finally
            {
                _loading = false;
            }
        }

        // A save still pending belongs to the competition it was typed for.
        _competitionSaveCts?.Cancel();
        if (_session.CurrentEvent is not { } competition)
            return;
        var (settings, iof) = await _busy.RunAsync(async () =>
        {
            var s = await _editor.GetMopCompetitionSettingsAsync();
            var i = s.Organisation is null ? await _editor.GetIofExportSettingsAsync() : null;
            return (s, i);
        });
        _loading = true;
        try
        {
            _competitionFolder = competition.FolderPath;
            CompetitionId = settings.CompetitionId;
            Password = settings.Password;
            var organisation = settings.Organisation ?? iof?.Organisation ?? IofOrganisationSource.Club;
            SelectedOrganisation = OrganisationOptions.First(o => o.Source == organisation);
        }
        finally
        {
            _loading = false;
        }
        UpdateStatus();
    }

    private void RebuildOptions()
    {
        var server = SelectedServer?.Server;
        var organisation = SelectedOrganisation?.Source;
        var loading = _loading;
        _loading = true; // a relabelled list is no edit
        try
        {
            ServerOptions.Clear();
            // «Свій сервер» first: the default (event-o.tech and other MeOS receivers give their own address).
            foreach (var s in new[] { MopServer.Custom, MopServer.OResults, MopServer.LiveResultat })
                ServerOptions.Add(new MopServerOption(s, Localization.Get($"Mop.Server.{s}")));
            OrganisationOptions.Clear();
            OrganisationOptions.Add(new MopOrganisationOption(IofOrganisationSource.Club, Localization.Get("IofExport.Organisation.Club")));
            OrganisationOptions.Add(new MopOrganisationOption(IofOrganisationSource.Region, Localization.Get("IofExport.Organisation.Region")));
            SelectedServer = ServerOptions.FirstOrDefault(o => o.Server == server)
                ?? ServerOptions.First(o => o.Server == MopServer.Custom);
            SelectedOrganisation = OrganisationOptions.FirstOrDefault(o => o.Source == organisation) ?? OrganisationOptions[0];
        }
        finally
        {
            _loading = loading;
        }
    }

    partial void OnSelectedServerChanged(MopServerOption? value) => ScheduleMachineSave();
    partial void OnCustomUrlChanged(string value) => ScheduleMachineSave();
    partial void OnCompressChanged(bool value) => ScheduleMachineSave();
    partial void OnSplitsAfterReadoutChanged(bool value) => ScheduleMachineSave();
    partial void OnPreviousDaysChanged(bool value) => ScheduleMachineSave();
    partial void OnIntervalSecondsChanged(int value) => ScheduleMachineSave();
    partial void OnOnChangeChanged(bool value) => ScheduleMachineSave();

    partial void OnCompetitionIdChanged(string value) => ScheduleCompetitionSave();
    partial void OnPasswordChanged(string value) => ScheduleCompetitionSave();
    partial void OnSelectedOrganisationChanged(MopOrganisationOption? value) => ScheduleCompetitionSave();

    [RelayCommand]
    private void ToggleRevealPassword() => RevealPassword = !RevealPassword;

    [RelayCommand]
    private void IncrementInterval() =>
        IntervalSeconds = Math.Min(MopConnectionSettings.MaxIntervalSeconds, IntervalSeconds + Step(IntervalSeconds, up: true));

    [RelayCommand]
    private void DecrementInterval() =>
        IntervalSeconds = Math.Max(MopConnectionSettings.MinIntervalSeconds, IntervalSeconds - Step(IntervalSeconds, up: false));

    // 5 s steps up to a minute, then 30 s.
    private static int Step(int value, bool up) => (up ? value >= 60 : value > 60) ? 30 : 5;

    /// <summary>This computer's settings on screen.</summary>
    public MopConnectionSettings MachineSettings() => new MopConnectionSettings
    {
        Server = Server,
        CustomUrl = CustomUrl,
        Compress = Compress,
        SplitsAfterReadout = SplitsAfterReadout,
        PreviousDays = PreviousDays,
        IntervalSeconds = IntervalSeconds,
        OnChange = OnChange,
    }.Normalized();

    /// <summary>The competition's settings on screen.</summary>
    public MopCompetitionSettings CompetitionSettings() => new MopCompetitionSettings
    {
        CompetitionId = CompetitionId,
        Password = Password,
        Organisation = SelectedOrganisation?.Source ?? IofOrganisationSource.Club,
    }.Normalized();

    // Saved a moment after the last change (typing must not write per key).
    private void ScheduleMachineSave()
    {
        if (_loading || !_machineLoaded)
            return;
        _machineSaveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _machineSaveCts = cts;
        SaveMachineLaterAsync(cts.Token).Forget();
    }

    private async Task SaveMachineLaterAsync(CancellationToken ct)
    {
        if (!await DelayAsync(ct))
            return;
        await _appSettings.SaveMopConnectionSettingsAsync(MachineSettings());
    }

    private void ScheduleCompetitionSave()
    {
        if (_loading || _competitionFolder is null)
            return;
        _competitionSaveCts?.Cancel();
        var cts = new CancellationTokenSource();
        _competitionSaveCts = cts;
        SaveCompetitionLaterAsync(_competitionFolder, cts.Token).Forget();
    }

    private async Task SaveCompetitionLaterAsync(string folder, CancellationToken ct)
    {
        if (!await DelayAsync(ct) || !SameCompetition(folder))
            return;
        await _editor.SaveMopCompetitionSettingsAsync(CompetitionSettings());
    }

    private bool SameCompetition(string folder) =>
        string.Equals(_session.CurrentEvent?.FolderPath, folder, StringComparison.Ordinal);

    private static async Task<bool> DelayAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(SaveDelay, ct);
            return true;
        }
        catch (OperationCanceledException)
        {
            return false;
        }
    }

    // ── Start / stop

    [RelayCommand]
    private async Task StartAsync()
    {
        if (IsRunning || _session.CurrentEvent is not { } competition)
            return;
        var machine = MachineSettings();
        var settings = CompetitionSettings();
        if (!MopConnectionSettings.IsValidUrl(machine.Url))
        {
            AppendLog(Localization.Get("Mop.Log.NoUrl"));
            return;
        }
        if (settings.CompetitionId.Length == 0)
        {
            AppendLog(Localization.Get("Mop.Log.NoCompetitionId"));
            return;
        }
        if (_session.CurrentDay is not { } day)
        {
            AppendLog(Localization.Get("Mop.Log.NoDay"));
            return;
        }

        // What is on screen is what the run uses, and what stays stored.
        _machineSaveCts?.Cancel();
        _competitionSaveCts?.Cancel();
        await _appSettings.SaveMopConnectionSettingsAsync(machine);
        if (string.Equals(_competitionFolder, competition.FolderPath, StringComparison.Ordinal))
            await _editor.SaveMopCompetitionSettingsAsync(settings);

        var server = ServerLabel(machine);
        _run = new MopRun(
            new MopPublisher(_editor, _uploader),
            new MopTarget(machine.Url, settings.CompetitionId, settings.Password.Length > 0 ? settings.Password : null, machine.Compress),
            day.Id, day.Number,
            new MopOptions(settings.Organisation ?? IofOrganisationSource.Club, machine.SplitsAfterReadout, machine.PreviousDays,
                Localization.Get("Header.Day")),
            machine.IntervalSeconds, server);
        _last = null;
        _zipNoted = false;
        _firstSendLogged = false;
        IsRunning = true;
        AppendLog(string.Format(Localization.Get("Mop.Log.Started"), day.Number, server, MopUploadRequest.CompetitionHeader(settings.CompetitionId)));
        _log.Action($"MOP: started (day {day.Number}, {server}, every {machine.IntervalSeconds} s{(machine.OnChange ? " and on change" : string.Empty)})");
        _runner.Start(competition.FolderPath, TimeSpan.FromSeconds(machine.IntervalSeconds), PublishOnceAsync,
            tickOnChange: machine.OnChange);
        UpdateStatus();
    }

    [RelayCommand]
    private void Stop() => _runner.Stop();

    /// <summary>«Надіслати все заново»: the next send carries everything, and it comes now rather than at the interval.</summary>
    [RelayCommand]
    private void SendAllAgain()
    {
        if (_run is not { } run)
            return;
        run.Publisher.SendAllAgain();
        AppendLog(Localization.Get("Mop.Log.SendAll"));
        _runner.Wake();
    }

    // Stopped from the tab, the top bar or by another competition.
    private void OnStopped()
    {
        _run = null;
        IsRunning = false;
        OnPropertyChanged(nameof(IsPaused));
        AppendLog(Localization.Get("Mop.Log.Stopped"));
        _log.Action("MOP: stopped");
        UpdateStatus();
    }

    // One tick (a pool thread): send what the server does not have yet, then report it.
    private async Task PublishOnceAsync(CancellationToken ct)
    {
        if (_run is not { } run)
            return;
        var result = await run.Publisher.PublishAsync(run.Target, run.DayId, run.Options, ct);
        _runner.ReportSuccess();

        if (result.ZipRejected && !_zipNoted)
        {
            // The server cannot read a zipped body: this run sends plain text, and so will the next ones.
            _zipNoted = true;
            AppendLog(Localization.Get("Mop.Log.NoZip"));
            Dispatcher.UIThread.Post(() => Compress = false);
        }
        var sentAt = _last?.OkAt;
        if (result.Sent)
        {
            sentAt = DateTime.Now;
            AppendLog(result.Complete
                ? string.Format(Localization.Get("Mop.Log.Complete"), result.Elements, result.Posts, result.Competitors, result.Teams)
                : string.Format(Localization.Get("Mop.Log.Diff"), result.Elements));
            if (!_firstSendLogged)
            {
                // One line per run in the activity log that the server really took the day (not just «started»).
                _firstSendLogged = true;
                _log.Info($"MOP: day {run.DayNumber} sent to {run.Server} ({result.Competitors} competitors, {result.Teams} teams)");
            }
        }
        _last = new LastSend(result.Competitors, result.Teams, sentAt);
        Dispatcher.UIThread.Post(UpdateStatus);
        _runner.RefreshStatus();
    }

    // ── Status lines

    private void UpdateStatus()
    {
        IsFailing = IsRunning && _runner.ConsecutiveFailures > 0 && !_runner.IsPaused;
        if (_run is not { } run || !IsRunning)
        {
            StatusText = Localization.Get("Mop.Status.Stopped");
            return;
        }
        if (_runner.IsPaused)
        {
            StatusText = string.Format(Localization.Get("Mop.Status.Paused"), run.DayNumber);
            return;
        }
        if (IsFailing)
        {
            StatusText = string.Format(Localization.Get("Mop.Status.Failing"), run.DayNumber, _runner.ConsecutiveFailures);
            return;
        }
        var status = string.Format(Localization.Get("Mop.Status.Running"), run.DayNumber);
        if (_last is { OkAt: { } at } last)
            status += " · " + string.Format(Localization.Get("Mop.Status.Sent"), last.Competitors, last.Teams, $"{at:HH:mm:ss}");
        StatusText = status;
    }

    private string ActivityStatus(BackgroundActivityState state, int failures)
    {
        var run = _run;
        var server = run?.Server ?? string.Empty;
        var interval = run?.IntervalSeconds ?? IntervalSeconds;
        return state switch
        {
            BackgroundActivityState.Failing => string.Format(Localization.Get("Activity.Mop.StatusFailing"), server, failures),
            BackgroundActivityState.Paused => string.Format(Localization.Get("Activity.Mop.StatusPaused"), server, interval),
            _ => string.Format(Localization.Get("Activity.Mop.Status"), server, interval,
                _last is { OkAt: { } at } ? $"{at:HH:mm:ss}" : "—"),
        };
    }

    // OResults / liveresultat by name, any other server by its host.
    private string ServerLabel(MopConnectionSettings settings) => settings.Server switch
    {
        MopServer.Custom => Uri.TryCreate(settings.Url, UriKind.Absolute, out var uri) ? uri.Host : settings.Url,
        _ => Localization.Get($"Mop.Server.{settings.Server}"),
    };

    /// <summary>A failed tick as the localization key of its reason and the technical detail (the server's answer).</summary>
    public static (string Key, string Detail) FailureOf(Exception ex) => ex switch
    {
        MopServerException { Status: MopServerStatus.BadPassword } m => ("Mop.Log.Error.BadPassword", m.Detail),
        MopServerException { Status: MopServerStatus.BadCompetition } m => ("Mop.Log.Error.BadCompetition", m.Detail),
        MopServerException { Status: MopServerStatus.Error } m => ("Mop.Log.Error.ServerError", m.Detail),
        MopServerException m => ("Mop.Log.Error.NotMop", m.Detail),
        PublishException p => ($"Mop.Log.Error.{p.Kind}", p.Detail),
        _ => ("Mop.Log.Error.Unknown", Flatten(ex)),
    };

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

    // One start-to-stop: the publisher (it holds what the server has), where to, which day, what goes in.
    private sealed record MopRun(
        MopPublisher Publisher, MopTarget Target, Guid DayId, int DayNumber, MopOptions Options, int IntervalSeconds, string Server);

    // What the server holds after the last tick, and when it last answered OK.
    private sealed record LastSend(int Competitors, int Teams, DateTime? OkAt);
}
