using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.Services;

/// <summary>What «API для табло» is doing on this computer.</summary>
public enum MeosApiControllerState
{
    /// <summary>Switched off in the settings.</summary>
    Off,
    Running,
    /// <summary>Switched on, but the server could not start (<see cref="MeosApiController.Error"/>).</summary>
    Failed,
    /// <summary>Switched on, but this window is a network station: the host serves the competition.</summary>
    Station,
}

/// <summary>
/// Runs «API для табло» (<see cref="IMeosApiServer"/>, the MeOS-style API) as this computer's settings and the window's
/// role say: on when switched on and the window is alone or the network host, off on a station (a role switch stops and
/// restarts it by itself). Started once from <c>App</c> after the window is up (<see cref="StartAsync"/>); the page applies
/// new settings through <see cref="ApplyAsync"/> (saved to app.db, the server restarted only when the port, the access or
/// the password changed). Start, stop and failures go to the activity log; the last requests are kept for the page.
/// Events are raised on the thread that caused them — a view model marshals to the UI itself.
/// </summary>
public sealed class MeosApiController
{
    /// <summary>How many answered requests <see cref="RecentRequests"/> keeps.</summary>
    public const int RequestLogSize = 200;

    private readonly IMeosApiServer _server;
    private readonly IAppSettingsService _appSettings;
    private readonly IWorkspaceMode _mode;
    private readonly ILocalizationService _localization;
    private readonly IActivityLog _log;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Queue<MeosApiRequestInfo> _requests = new();
    private MeosApiSettings _settings = new();
    private bool _loaded;
    private ServerKey? _running;
    private (string Culture, MeosApiTexts Texts)? _texts;

    // What the server was started with; another value needs a restart.
    private sealed record ServerKey(int Port, bool LanAccess, string Password);

    public MeosApiController(
        IMeosApiServer server,
        IAppSettingsService appSettings,
        IWorkspaceMode mode,
        ILocalizationService localization,
        IActivityLog log)
    {
        _server = server;
        _appSettings = appSettings;
        _mode = mode;
        _localization = localization;
        _log = log;
        // Off the switching thread (often the UI's): starting Kestrel binds sockets and builds a host.
        _mode.Changed += (_, _) => Task.Run(() => ReconcileAsync()).Forget();
        _server.RequestServed += OnRequestServed;
    }

    /// <summary>The settings in force (as last read or applied).</summary>
    public MeosApiSettings Settings => _settings;

    public MeosApiControllerState State =>
        !_settings.Enabled ? MeosApiControllerState.Off
        : _mode.IsStation ? MeosApiControllerState.Station
        : _server.State switch
        {
            MeosApiServerState.Running => MeosApiControllerState.Running,
            MeosApiServerState.Failed => MeosApiControllerState.Failed,
            _ => MeosApiControllerState.Off,
        };

    /// <summary>The port it listens on (the next free one when the wanted port was taken), while running.</summary>
    public int? Port => _server.State == MeosApiServerState.Running ? _server.Port : null;

    /// <summary>The addresses to give a scoreboard: <c>http://&lt;LAN address&gt;:&lt;port&gt;/meos</c>…, then this computer's.</summary>
    public IReadOnlyList<string> Urls => _server.Urls;

    /// <summary>Why the server could not start.</summary>
    public string? Error => _server.State == MeosApiServerState.Failed ? _server.Error : null;

    /// <summary>The state in a line for the page and the top bar.</summary>
    public string StatusText => State switch
    {
        MeosApiControllerState.Running when Port is { } port && port != _settings.Port =>
            string.Format(_localization.Get("MeosApi.State.RunningOtherPort"), port, _settings.Port),
        MeosApiControllerState.Running => string.Format(_localization.Get("MeosApi.State.Running"), Port),
        MeosApiControllerState.Failed => string.Format(_localization.Get("MeosApi.State.Failed"), Error),
        MeosApiControllerState.Station => _localization.Get("MeosApi.State.Station"),
        _ => _localization.Get("MeosApi.State.Off"),
    };

    /// <summary>The last answered requests, oldest first.</summary>
    public IReadOnlyList<MeosApiRequestInfo> RecentRequests
    {
        get
        {
            lock (_requests)
                return _requests.ToList();
        }
    }

    /// <summary>Requests answered in the last minute.</summary>
    public int RequestsLastMinute
    {
        get
        {
            var since = DateTimeOffset.Now.AddMinutes(-1);
            lock (_requests)
                return _requests.Count(r => r.At >= since);
        }
    }

    /// <summary>The state, the settings or the port changed.</summary>
    public event EventHandler? Changed;

    /// <summary>A request was answered (on a server thread).</summary>
    public event EventHandler<MeosApiRequestInfo>? RequestServed;

    /// <summary>Reads this computer's settings and starts serving when switched on (once, at the window's start).</summary>
    public async Task StartAsync(CancellationToken cancellationToken = default)
    {
        _settings = await _appSettings.GetMeosApiSettingsAsync(cancellationToken);
        _loaded = true;
        await ReconcileAsync(cancellationToken);
    }

    /// <summary>Saves new settings for this computer and starts, restarts or stops the server to match (on the thread
    /// pool, so a page may await it from the UI thread).</summary>
    public async Task ApplyAsync(MeosApiSettings settings, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = settings.Normalized();
        await _appSettings.SaveMeosApiSettingsAsync(normalized, cancellationToken);
        _settings = normalized;
        _loaded = true;
        await Task.Run(() => ReconcileAsync(cancellationToken), cancellationToken);
    }

    /// <summary>Stops serving (the window closes); the settings stay as they are.</summary>
    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            if (_running is null && _server.State == MeosApiServerState.Off)
                return;
            await _server.StopAsync();
            if (_running is not null)
                _log.Info("MeOS API: stopped");
            _running = null;
            _loaded = false;
        }
        finally
        {
            _gate.Release();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private async Task ReconcileAsync(CancellationToken cancellationToken = default)
    {
        if (!_loaded)
            return;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var settings = _settings;
            if (!settings.Enabled || _mode.IsStation)
            {
                if (_running is not null || _server.State != MeosApiServerState.Off)
                {
                    await _server.StopAsync();
                    if (_running is not null)
                        _log.Info(_mode.IsStation ? "MeOS API: stopped — this window is now a network station" : "MeOS API: stopped");
                    _running = null;
                }
                return;
            }

            var wanted = new ServerKey(settings.Port, settings.LanAccess, settings.Password);
            if (wanted == _running && _server.State == MeosApiServerState.Running)
                return;
            await _server.StartAsync(new MeosApiServerOptions(settings.Port, settings.LanAccess, settings.Password, Texts), cancellationToken);
            if (_server.State == MeosApiServerState.Running)
            {
                _running = wanted;
                var port = _server.Port;
                _log.Info($"MeOS API: serving on port {port}{(port != settings.Port ? $" (port {settings.Port} is taken)" : string.Empty)}"
                          + $", {(settings.LanAccess ? "local network" : "this computer only")}, {(settings.Password.Length > 0 ? "with a password" : "no password")}");
            }
            else
            {
                _running = null;
                _log.Info($"MeOS API: could not start on port {settings.Port}: {_server.Error}");
            }
        }
        finally
        {
            _gate.Release();
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    // The answers' texts in the window's language (read by the server on every request, rebuilt on a language switch).
    private MeosApiTexts Texts()
    {
        var culture = _localization.CurrentCulture.Name;
        if (_texts is { } cached && cached.Culture == culture)
            return cached.Texts;
        var texts = new MeosApiTexts(
            _localization.Get("Header.Day"),
            _localization.Get("IofExport.LegLabel"),
            MeosApiTexts.IndexKeys.ToDictionary(k => k, k => _localization.Get("MeosApi.Index." + k)))
        {
            Text = _localization.Get
        };
        _texts = (culture, texts);
        return texts;
    }

    private void OnRequestServed(object? sender, MeosApiRequestInfo request)
    {
        lock (_requests)
        {
            _requests.Enqueue(request);
            while (_requests.Count > RequestLogSize)
                _requests.Dequeue();
        }
        RequestServed?.Invoke(this, request);
    }
}
