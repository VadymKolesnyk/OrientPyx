using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Services.MeosApi;
using OrientPyx.DataAccess.Network;
using OrientPyx.DataAccess.Network.Discovery;

namespace OrientPyx.DataAccess.MeosApi;

/// <summary>
/// The MeOS-style API over HTTP («API для табло»): a Kestrel app of its own (not the network host's server, where every
/// path needs a station token), modelled on <c>McpHttpServer</c>. Port: the wanted one, else the next free of
/// <see cref="PortRange"/> (<see cref="LocalPortBinder"/>); every interface (IPv4 and IPv6) or loopback only. Paths
/// <c>/meos</c> and <c>/</c> as in MeOS; GET only (405 otherwise, 404 for another path); with a password, a request
/// without the right <c>pwd</c> (query parameter or header) gets 401. Every answer carries
/// <c>Access-Control-Allow-Origin: *</c> like MeOS's, so a scoreboard page in a browser may read it. The answers come
/// from <see cref="MeosApiResponder"/>; a failure there is a 500 «Error (MeOS): …» and one activity-log line per minute
/// and message.
/// </summary>
public sealed class MeosApiHttpServer(MeosApiResponder responder, IActivityLog? log = null) : IMeosApiServer, IAsyncDisposable
{
    /// <summary>How many ports from the wanted one are tried.</summary>
    public const int PortRange = 20;

    private static readonly TimeSpan FailureLogQuiet = TimeSpan.FromMinutes(1);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Lock _failureGate = new();
    private WebApplication? _app;
    private bool _lanAccess;
    private string? _lastFailure;
    private DateTime _lastFailureAt;

    public MeosApiServerState State { get; private set; } = MeosApiServerState.Off;
    public int? Port { get; private set; }
    public string? Error { get; private set; }

    public IReadOnlyList<string> Urls
    {
        get
        {
            if (State != MeosApiServerState.Running || Port is not { } port)
                return [];
            var hosts = _lanAccess ? LocalNetwork.UsableAddressStrings() : [];
            return hosts.Append("127.0.0.1").Select(h => $"http://{h}:{port}/meos").ToList();
        }
    }

    public event EventHandler? Changed;
    public event EventHandler<MeosApiRequestInfo>? RequestServed;

    public async Task StartAsync(MeosApiServerOptions options, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await StopServerAsync();
            try
            {
                var (app, port) = await LocalPortBinder.StartAsync(p => Build(p, options), options.Port, PortRange, cancellationToken);
                _app = app;
                _lanAccess = options.LanAccess;
                Port = port;
                State = MeosApiServerState.Running;
                Error = null;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                State = MeosApiServerState.Failed;
                Port = null;
                Error = ex.Message;
            }
        }
        finally
        {
            _gate.Release();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task StopAsync()
    {
        await _gate.WaitAsync();
        try
        {
            await StopServerAsync();
            State = MeosApiServerState.Off;
            Port = null;
            Error = null;
        }
        finally
        {
            _gate.Release();
        }
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async ValueTask DisposeAsync() => await StopAsync();

    private async Task StopServerAsync()
    {
        if (_app is not { } app)
            return;
        _app = null;
        try
        {
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            await app.StopAsync(stop.Token);
        }
        catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
        {
        }
        await app.DisposeAsync();
    }

    private WebApplication Build(int port, MeosApiServerOptions options)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore();
        builder.WebHost.ConfigureKestrel(k =>
        {
            if (options.LanAccess)
                k.ListenAnyIP(port);
            else if (port == 0)
                k.Listen(System.Net.IPAddress.Loopback, 0); // Kestrel binds «localhost» (IPv4 + IPv6) only to a fixed port
            else
                k.ListenLocalhost(port);
            k.AddServerHeader = false;
        });
        var app = builder.Build();
        app.Run(http => HandleAsync(http, options));
        return app;
    }

    private async Task HandleAsync(HttpContext http, MeosApiServerOptions options)
    {
        var watch = Stopwatch.StartNew();
        http.Response.Headers.AccessControlAllowOrigin = "*";
        http.Response.Headers.CacheControl = "no-cache";
        var status = await AnswerAsync(http, options);
        RequestServed?.Invoke(this, new MeosApiRequestInfo(
            DateTimeOffset.Now, http.Connection.RemoteIpAddress?.ToString() ?? string.Empty, Describe(http.Request.Query),
            status, watch.ElapsedMilliseconds));
    }

    private async Task<int> AnswerAsync(HttpContext http, MeosApiServerOptions options)
    {
        if (!HttpMethods.IsGet(http.Request.Method))
        {
            http.Response.Headers.Allow = "GET";
            return await WriteAsync(http, MeosApiResponse.Error(StatusCodes.Status405MethodNotAllowed, "Only GET is supported"));
        }
        if (http.Request.Path.Value is not (null or "" or "/" or "/meos" or "/meos/"))
            return await WriteAsync(http, MeosApiResponse.Error(StatusCodes.Status404NotFound, "Unknown path; use /meos"));
        if (options.Password.Length > 0 && !PasswordMatches(http, options.Password))
            return await WriteAsync(http, MeosApiResponse.Error(StatusCodes.Status401Unauthorized, "Wrong or missing password (pwd)"));

        var query = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, values) in http.Request.Query)
            query[key] = values.FirstOrDefault() ?? string.Empty;

        MeosApiResponse answer;
        try
        {
            answer = await responder.RespondAsync(query, options.Texts(), http.RequestAborted);
        }
        catch (OperationCanceledException) when (http.RequestAborted.IsCancellationRequested)
        {
            return 499; // the client hung up
        }
        catch (Exception ex)
        {
            LogFailure(ex);
            answer = MeosApiResponse.Error(StatusCodes.Status500InternalServerError, "General Error: " + ex.Message);
        }
        return await WriteAsync(http, answer);
    }

    private static async Task<int> WriteAsync(HttpContext http, MeosApiResponse answer)
    {
        http.Response.StatusCode = answer.StatusCode;
        http.Response.ContentType = answer.ContentType;
        http.Response.ContentLength = answer.Body.Length;
        try
        {
            await http.Response.Body.WriteAsync(answer.Body, http.RequestAborted);
        }
        catch (OperationCanceledException)
        {
            // the client hung up
        }
        return answer.StatusCode;
    }

    private static bool PasswordMatches(HttpContext http, string password)
    {
        var given = http.Request.Query["pwd"].FirstOrDefault() ?? http.Request.Headers["pwd"].FirstOrDefault() ?? string.Empty;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given.Trim()), Encoding.UTF8.GetBytes(password));
    }

    // The query for the request log, without the password.
    private static string Describe(IQueryCollection query) =>
        string.Join('&', query.Where(q => !string.Equals(q.Key, "pwd", StringComparison.OrdinalIgnoreCase))
            .Select(q => $"{q.Key}={q.Value.FirstOrDefault()}"));

    private void LogFailure(Exception ex)
    {
        lock (_failureGate)
        {
            if (ex.Message == _lastFailure && DateTime.UtcNow - _lastFailureAt < FailureLogQuiet)
                return;
            _lastFailure = ex.Message;
            _lastFailureAt = DateTime.UtcNow;
        }
        log?.Error("MeOS API: answering a request", ex);
    }
}
