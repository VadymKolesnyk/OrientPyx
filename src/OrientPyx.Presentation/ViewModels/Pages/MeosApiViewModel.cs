using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Network;
using OrientPyx.DataAccess.Network.Diagnostics;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>An address of «API для табло» to give a scoreboard: what it returns and the URL.</summary>
public sealed record MeosApiLink(string Label, string Url);

/// <summary>
/// The «API для табло» tab of «Онлайн-результати»: this computer's MeOS-style API (<see cref="MeosApiController"/>) —
/// on / off (applied at once), the port, the local network or this computer only and the password (applied by
/// «Застосувати»), the state, the addresses to copy, the last requests and the firewall check / fix through the
/// «Спільна робота» diagnostics. On a network station the API does not run (the host serves the competition).
/// While it serves (or fails to start) it is the top-bar activity «API для табло» (⏹ = switch off, ⚙ = this tab; no
/// pause — it is a server). The controller raises its events on any thread; this view model marshals to the UI thread.
/// </summary>
public sealed partial class MeosApiViewModel : ObservableObject
{
    private readonly MeosApiController _controller;
    private readonly IStationDiagnostics _diagnostics;
    private readonly IActivityLog _log;
    private readonly IBackgroundActivityService _activities;
    private readonly OutputActivity _activity;
    private DispatcherTimer? _activityTimer;
    private bool _activityShown;

    // The requests-a-minute count of the top-bar line goes stale without requests: refreshed this often while shown.
    private static readonly TimeSpan ActivityRefresh = TimeSpan.FromSeconds(10);

    // The settings the fields were filled from: an edit differs from them until «Застосувати».
    private MeosApiSettings _shown = new();
    private bool _loading;
    private int _refreshQueued;
    private IReadOnlyList<string> _shownUrls = [];
    private string _shownLinksPassword = string.Empty;

    public MeosApiViewModel(
        MeosApiController controller,
        IStationDiagnostics diagnostics,
        ILocalizationService localization,
        IBackgroundActivityService activities,
        IActivityLog log)
    {
        _controller = controller;
        _diagnostics = diagnostics;
        _activities = activities;
        _log = log;
        Localization = localization;
        _activity = new OutputActivity(localization, "Activity.MeosApi.Title",
            pause: static () => { }, resume: static () => { },
            stop: () => Dispatcher.UIThread.Post(() => Enabled = false),
            openSettings: () => OpenRequested?.Invoke(this, EventArgs.Empty),
            canPause: false);
        Fill(controller.Settings);
        _controller.Changed += (_, _) => QueueRefresh();
        _controller.RequestServed += (_, _) => QueueRefresh();
        localization.PropertyChanged += (_, _) => QueueRefresh(rebuildLinks: true);
        QueueRefresh(rebuildLinks: true);
    }

    public ILocalizationService Localization { get; }

    /// <summary>The top-bar activity's «go to the page»: the page shows this tab.</summary>
    public event EventHandler? OpenRequested;

    /// <summary>«Увімкнути API» — applied (saved and the server started / stopped) as soon as it is switched.</summary>
    [ObservableProperty]
    private bool _enabled;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty))]
    private string _portText = MeosApiSettings.DefaultPort.ToString(CultureInfo.InvariantCulture);

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty), nameof(LocalOnly), nameof(ShowNoPasswordWarning), nameof(ShowFirewall))]
    private bool _lanAccess = true;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsDirty), nameof(ShowNoPasswordWarning))]
    private string _password = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(PasswordChar))]
    private bool _revealPassword;

    [ObservableProperty]
    private string _errorText = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(CanApply))]
    private bool _isApplying;

    [ObservableProperty]
    private bool _isCheckingFirewall;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasFirewallCheck))]
    private CheckRowViewModel? _firewallCheck;

    /// <summary>The second radio button: only this computer (the same setting as <see cref="LanAccess"/>).</summary>
    public bool LocalOnly
    {
        get => !LanAccess;
        set => LanAccess = !value;
    }

    public char PasswordChar => RevealPassword ? '\0' : '•';

    /// <summary>The port, the access or the password differ from what is in force.</summary>
    public bool IsDirty =>
        PortText.Trim() != _shown.Port.ToString(CultureInfo.InvariantCulture)
        || LanAccess != _shown.LanAccess
        || Password.Trim() != _shown.Password;

    public bool CanApply => IsDirty && !IsApplying;

    /// <summary>Open to the whole local network with no password: anyone on it reads the results.</summary>
    public bool ShowNoPasswordWarning => LanAccess && string.IsNullOrWhiteSpace(Password);

    public MeosApiControllerState State => _controller.State;
    public bool IsRunning => State == MeosApiControllerState.Running;
    public bool IsFailed => State == MeosApiControllerState.Failed;
    public bool IsStation => State == MeosApiControllerState.Station;
    public string StateText => _controller.StatusText;

    /// <summary>The firewall matters only when other computers connect.</summary>
    public bool ShowFirewall => LanAccess && !IsStation;
    public bool HasFirewallCheck => FirewallCheck is not null;

    /// <summary>The addresses to give a scoreboard (while running): the API's own, then the common requests.</summary>
    public ObservableCollection<MeosApiLink> Links { get; } = [];
    public bool HasLinks => Links.Count > 0;

    /// <summary>The requests of the last minute and the latest one.</summary>
    public string RequestsText
    {
        get
        {
            var recent = _controller.RecentRequests;
            if (recent.Count == 0)
                return Localization.Get("OnlineResults.Api.Requests.None");
            var last = recent[^1];
            return string.Format(CultureInfo.CurrentCulture, Localization.Get("OnlineResults.Api.Requests"),
                _controller.RequestsLastMinute, last.At.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture),
                last.Client, string.IsNullOrEmpty(last.Query) ? "/" : last.Query, last.StatusCode);
        }
    }

    /// <summary>The last requests, newest first, one a line (for the log box).</summary>
    public string RequestsLog => string.Join(Environment.NewLine, _controller.RecentRequests.Reverse().Take(50).Select(r =>
        $"{r.At.ToLocalTime():HH:mm:ss}  {r.Client}  {(string.IsNullOrEmpty(r.Query) ? "/" : r.Query)}  → {r.StatusCode}  {r.Milliseconds} ms"));

    /// <summary>Called when the page is shown: the state may have changed meanwhile.</summary>
    public void Refresh() => RefreshNow(rebuildLinks: true);

    partial void OnEnabledChanged(bool value)
    {
        if (_loading)
            return;
        // The switch applies what is in force with the new on / off; valid edits of the other fields go along.
        var settings = Current(out _) ?? Copy(_shown);
        settings.Enabled = value;
        ApplyAsync(settings).Forget();
    }

    partial void OnPortTextChanged(string value) => OnPropertyChanged(nameof(CanApply));
    partial void OnLanAccessChanged(bool value) => OnPropertyChanged(nameof(CanApply));
    partial void OnPasswordChanged(string value) => OnPropertyChanged(nameof(CanApply));

    [RelayCommand]
    private void ToggleRevealPassword() => RevealPassword = !RevealPassword;

    /// <summary>«Застосувати»: saves the port, the access and the password; the server restarts to match.</summary>
    [RelayCommand]
    private async Task ApplyAsync()
    {
        var settings = Current(out var error);
        if (settings is null)
        {
            ErrorText = error;
            return;
        }
        await ApplyAsync(settings);
    }

    [RelayCommand]
    private async Task CheckFirewallAsync()
    {
        if (IsCheckingFirewall)
            return;
        IsCheckingFirewall = true;
        try
        {
            var port = CheckPort;
            var checks = await Task.Run(() => _diagnostics.RunHostChecksAsync(port));
            var firewall = checks.FirstOrDefault(c => c.Key == StationDiagnostics.Checks.FirewallRule);
            FirewallCheck = firewall is null ? null : Row(firewall);
        }
        catch (Exception ex)
        {
            _log.Error("MeOS API: firewall check", ex);
            ErrorText = ex.Message;
        }
        finally
        {
            IsCheckingFirewall = false;
        }
    }

    [RelayCommand]
    private async Task FixFirewallAsync()
    {
        if (FirewallCheck is not { FixKey: { } key } row || row.IsFixing)
            return;
        row.IsFixing = true;
        try
        {
            var port = CheckPort;
            var updated = await Task.Run(() => _diagnostics.ApplyFixAsync(key, port));
            _log.Action($"MeOS API: firewall fix '{key}' (port {port}) → {updated.State}");
            FirewallCheck = Row(updated);
        }
        catch (Exception ex)
        {
            _log.Error($"MeOS API: firewall fix '{key}'", ex);
            ErrorText = ex.Message;
        }
        finally
        {
            row.IsFixing = false;
        }
    }

    // The port the firewall must let in: the one it listens on, else the one set.
    private int CheckPort => _controller.Port ?? _shown.Port;

    // A check row for this tab. The Windows check only asks whether the «OrientPyx» rule exists, and that rule may let in
    // only the network host's port — so where it would offer «Прибрати правило» (which would also shut the host out),
    // this tab offers «Додати правило брандмауера» for the API's port instead.
    private CheckRowViewModel Row(DiagnosticCheck check) =>
        new(check.Fix?.Key == StationDiagnostics.Fixes.RemoveFirewallRule
            ? check with { Fix = new DiagnosticFix(StationDiagnostics.Fixes.AddFirewallRule, NeedsElevation: true) }
            : check, Localization);

    private async Task ApplyAsync(MeosApiSettings settings)
    {
        IsApplying = true;
        ErrorText = string.Empty;
        try
        {
            await Task.Run(() => _controller.ApplyAsync(settings));
            _log.Action($"MeOS API settings: {(settings.Enabled ? "on" : "off")}, port {settings.Port}, "
                        + $"{(settings.LanAccess ? "local network" : "this computer only")}, {(settings.Password.Trim().Length > 0 ? "with a password" : "no password")}");
        }
        catch (Exception ex)
        {
            _log.Error("MeOS API: apply settings", ex);
            ErrorText = ex.Message;
        }
        finally
        {
            IsApplying = false;
        }
        Fill(_controller.Settings);
        RefreshNow(rebuildLinks: true);
    }

    // The fields as settings, or null with the reason when the port is not a port.
    private MeosApiSettings? Current(out string error)
    {
        error = string.Empty;
        if (!int.TryParse(PortText.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var port) || port is < 1 or > 65535)
        {
            error = Localization.Get("OnlineResults.Api.BadPort");
            return null;
        }
        return new MeosApiSettings { Enabled = Enabled, Port = port, LanAccess = LanAccess, Password = Password.Trim() };
    }

    private static MeosApiSettings Copy(MeosApiSettings settings) => new()
    {
        Enabled = settings.Enabled,
        Port = settings.Port,
        LanAccess = settings.LanAccess,
        Password = settings.Password,
    };

    private static bool Same(MeosApiSettings a, MeosApiSettings b) =>
        a.Enabled == b.Enabled && a.Port == b.Port && a.LanAccess == b.LanAccess && a.Password == b.Password;

    private void Fill(MeosApiSettings settings)
    {
        _loading = true;
        try
        {
            _shown = Copy(settings);
            Enabled = settings.Enabled;
            PortText = settings.Port.ToString(CultureInfo.InvariantCulture);
            LanAccess = settings.LanAccess;
            Password = settings.Password;
        }
        finally
        {
            _loading = false;
        }
        OnPropertyChanged(nameof(IsDirty));
        OnPropertyChanged(nameof(CanApply));
    }

    // Events come from server threads and may come in bursts: one refresh on the UI thread at a time.
    private void QueueRefresh(bool rebuildLinks = false)
    {
        if (rebuildLinks)
            _shownUrls = [];
        if (Interlocked.Exchange(ref _refreshQueued, 1) == 1)
            return;
        Dispatcher.UIThread.Post(() =>
        {
            Interlocked.Exchange(ref _refreshQueued, 0);
            RefreshNow(rebuildLinks: false);
        });
    }

    private void RefreshNow(bool rebuildLinks)
    {
        // Settings read after the window started (or applied elsewhere) refill untouched fields.
        if (!IsApplying && !IsDirty && !Same(_shown, _controller.Settings))
            Fill(_controller.Settings);
        if (rebuildLinks)
            _shownUrls = [];
        RebuildLinks();
        OnPropertyChanged(nameof(State));
        OnPropertyChanged(nameof(IsRunning));
        OnPropertyChanged(nameof(IsFailed));
        OnPropertyChanged(nameof(IsStation));
        OnPropertyChanged(nameof(StateText));
        OnPropertyChanged(nameof(ShowFirewall));
        OnPropertyChanged(nameof(RequestsText));
        OnPropertyChanged(nameof(RequestsLog));
        UpdateActivity();
    }

    // «API для табло» in the top bar while it serves (green) or failed to start (red); gone when off or on a station.
    private void UpdateActivity()
    {
        var state = State;
        if (state is not (MeosApiControllerState.Running or MeosApiControllerState.Failed))
        {
            if (_activityShown)
            {
                _activityShown = false;
                _activityTimer?.Stop();
                _activities.Unregister(_activity);
            }
            return;
        }

        _activity.State = state == MeosApiControllerState.Failed ? BackgroundActivityState.Failing : BackgroundActivityState.Running;
        _activity.StatusText = state == MeosApiControllerState.Failed
            ? StateText
            : string.Format(CultureInfo.CurrentCulture, Localization.Get("Activity.MeosApi.Status"), _controller.Port, _controller.RequestsLastMinute);
        if (_activityShown)
            return;
        _activityShown = true;
        _activities.Register(_activity);
        if (_activityTimer is null)
        {
            _activityTimer = new DispatcherTimer { Interval = ActivityRefresh };
            _activityTimer.Tick += (_, _) => UpdateActivity();
        }
        _activityTimer.Start();
    }

    private void RebuildLinks()
    {
        var urls = IsRunning ? _controller.Urls : [];
        var password = _controller.Settings.Password;
        if (urls.SequenceEqual(_shownUrls) && password == _shownLinksPassword && (urls.Count == 0) == (Links.Count == 0))
            return;
        _shownUrls = urls.ToList();
        _shownLinksPassword = password;
        Links.Clear();
        foreach (var url in urls)
            Links.Add(new MeosApiLink(Localization.Get("OnlineResults.Api.Link.Base"), url));
        // The common requests on the first address (the LAN one when there is a LAN).
        if (urls.Count > 0)
        {
            var pwd = password.Length > 0 ? "&pwd=" + Uri.EscapeDataString(password) : string.Empty;
            var first = urls[0];
            Links.Add(new MeosApiLink(Localization.Get("OnlineResults.Api.Link.Results"), $"{first}?get=iofresult{pwd}"));
            Links.Add(new MeosApiLink(Localization.Get("OnlineResults.Api.Link.StartList"), $"{first}?get=iofstart{pwd}"));
            Links.Add(new MeosApiLink(Localization.Get("OnlineResults.Api.Link.Difference"), $"{first}?difference=zero{pwd}"));
        }
        OnPropertyChanged(nameof(HasLinks));
    }
}
