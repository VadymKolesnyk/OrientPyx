using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>Whether the API server listens.</summary>
public enum MeosApiServerState
{
    Off,
    Running,
    /// <summary>The last start failed (<see cref="IMeosApiServer.Error"/> says why).</summary>
    Failed,
}

/// <summary>
/// How the API server listens: the wanted port (the next free of 20 when taken; 0 = any free port), every network
/// interface or loopback only, the password (blank = none) and the window's texts, read on every request so a language
/// switch reaches the next answer.
/// </summary>
public sealed record MeosApiServerOptions(int Port, bool LanAccess, string Password, Func<MeosApiTexts> Texts);

/// <summary>
/// The localized texts of the API's answers (BusinessLogic has no strings): «День» in the event name of one day of
/// several, «етап» of a relay leg class, and the captions of the index page by <see cref="IndexKeys"/> (a missing one
/// falls back to English).
/// </summary>
public sealed record MeosApiTexts(string DayLabel, string LegLabel, IReadOnlyDictionary<string, string> Index)
{
    /// <summary>A localization key → its text (plugin column labels); null = no labels.</summary>
    public Func<string, string>? Text { get; init; }

    /// <summary>The captions of the index page.</summary>
    public static readonly IReadOnlyList<string> IndexKeys =
    [
        "Title", "Intro", "NoCompetition", "Results", "StartList", "Competition", "Classes", "Organizations", "Controls",
        "Competitors", "Teams", "Status", "Difference", "Result", "Lookup", "Unsupported",
    ];

    /// <summary>English texts (tests, and the fallback of a missing caption).</summary>
    public static MeosApiTexts Default { get; } = new("Day", "leg", new Dictionary<string, string>
    {
        ["Title"] = "OrientPyx — API for scoreboards",
        ["Intro"] = "The requests of the MeOS information server (…/meos?get=…). The data: the competition and day open in OrientPyx (or ?event=<identifier>&day=<N>).",
        ["NoCompetition"] = "No competition is open.",
        ["Results"] = "Results with splits (IOF XML 3.0)",
        ["StartList"] = "Start list (IOF XML 3.0)",
        ["Competition"] = "Competition (MOP)",
        ["Classes"] = "Classes (MOP)",
        ["Organizations"] = "Organisations (MOP)",
        ["Controls"] = "Controls (MOP)",
        ["Competitors"] = "Competitors (MOP)",
        ["Teams"] = "Relay teams (MOP)",
        ["Status"] = "Server status",
        ["Difference"] = "Everything, then only the changes (MOP)",
        ["Result"] = "Results with places (MeOS; &class=, &leg=, &limit=, &type=, &preliminary=)",
        ["Lookup"] = "A competitor with splits (MeOS; by card, id, bib or name)",
        ["Unsupported"] = "Not supported (answered «Error (MeOS): …»): results at or from a control (to=, from= — there are no radio controls), result modules (module=), totals over earlier stages (total=true), rankings across groups or courses (type=GlobalIndividual, CourseIndividual, GlobalTeam), the runner database (lookup=dbcompetitor, dbclub), MeOS's HTML lists, entries and images.",
    });

    /// <summary>A caption of the index page.</summary>
    public string Caption(string key) =>
        Index.TryGetValue(key, out var text) && !string.IsNullOrWhiteSpace(text) ? text
        : Default.Index.TryGetValue(key, out var fallback) ? fallback : key;
}

/// <summary>One request the API answered: when, from which address, the query (without the password), the HTTP status
/// and how long it took.</summary>
public sealed record MeosApiRequestInfo(DateTimeOffset At, string Client, string Query, int StatusCode, long Milliseconds);

/// <summary>
/// The MeOS-style HTTP API («API для табло», MeOS <c>restserver.cpp</c>): GET <c>/meos?get=…</c> / <c>?difference=…</c>
/// over the open competition, for scoreboards and programs written for MeOS. A Kestrel app of its own in DataAccess
/// (<c>MeosApi/MeosApiHttpServer</c>); the answers come from <c>Services/MeosApi/MeosApiResponder</c>. Per machine, never
/// routed; started and stopped by the window (settings + role: never on a station).
/// </summary>
public interface IMeosApiServer
{
    MeosApiServerState State { get; }

    /// <summary>The port it listens on while running.</summary>
    int? Port { get; }

    /// <summary>Why the last start failed.</summary>
    string? Error { get; }

    /// <summary>The addresses to give a client while running: <c>http://&lt;LAN address&gt;:&lt;port&gt;/meos</c> per usable
    /// interface (with LAN access), then <c>http://127.0.0.1:&lt;port&gt;/meos</c>.</summary>
    IReadOnlyList<string> Urls { get; }

    /// <summary>(Re)starts listening with <paramref name="options"/>; a failure leaves <see cref="MeosApiServerState.Failed"/>,
    /// never throws (except a cancellation).</summary>
    Task StartAsync(MeosApiServerOptions options, CancellationToken cancellationToken = default);

    Task StopAsync();

    /// <summary>The state changed (raised on the thread that started / stopped it).</summary>
    event EventHandler? Changed;

    /// <summary>A request was answered (raised on a server thread).</summary>
    event EventHandler<MeosApiRequestInfo>? RequestServed;
}
