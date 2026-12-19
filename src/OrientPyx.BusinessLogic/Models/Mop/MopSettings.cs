namespace OrientPyx.BusinessLogic.Models.Mop;

/// <summary>The MOP servers «Онлайн-результати → MOP» offers; <see cref="Custom"/> = an address typed by hand.</summary>
public enum MopServer
{
    OResults,
    LiveResultat,
    Custom
}

/// <summary>
/// The MOP output of this computer (app.db): which server, how often, and what goes into the documents. The competition's
/// id and password on that server are the competition's own (<see cref="MopCompetitionSettings"/>, event.db).
/// </summary>
public sealed class MopConnectionSettings
{
    public const int DefaultIntervalSeconds = 15;
    public const int MinIntervalSeconds = 5;
    public const int MaxIntervalSeconds = 3600;

    /// <summary>OResults' MOP endpoint.</summary>
    public const string OResultsUrl = "https://api.oresults.eu/meos";

    /// <summary>liveresultat.orientering.se through MeOS's bridge on melin.nu.</summary>
    public const string LiveResultatUrl = "https://www.melin.nu/online/emma/emmaupdate.php";

    public MopServer Server { get; set; } = MopServer.Custom;

    /// <summary>The address of «Свій сервер», kept while another server is chosen.</summary>
    public string CustomUrl { get; set; } = string.Empty;

    /// <summary>Zip a body over 1 KB (a server answering NOZIP turns it off for the run).</summary>
    public bool Compress { get; set; } = true;

    /// <summary>Every course split once a runner is read out (MeOS «send complete card»).</summary>
    public bool SplitsAfterReadout { get; set; } = true;

    /// <summary>The total of the earlier days goes in &lt;input&gt; (individual groups).</summary>
    public bool PreviousDays { get; set; }

    public int IntervalSeconds { get; set; } = DefaultIntervalSeconds;

    /// <summary>Also send soon after every data change of the competition (the interval stays as the fallback).</summary>
    public bool OnChange { get; set; } = true;

    /// <summary>The address the documents are posted to.</summary>
    public string Url => UrlOf(Server, CustomUrl);

    public static string UrlOf(MopServer server, string customUrl) => server switch
    {
        MopServer.OResults => OResultsUrl,
        MopServer.LiveResultat => LiveResultatUrl,
        _ => (customUrl ?? string.Empty).Trim(),
    };

    /// <summary>True for an absolute http(s) address.</summary>
    public static bool IsValidUrl(string url) =>
        Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https";

    /// <summary>A copy with a known server, trimmed text and the interval in range.</summary>
    public MopConnectionSettings Normalized() => new()
    {
        Server = Enum.IsDefined(Server) ? Server : MopServer.Custom,
        CustomUrl = (CustomUrl ?? string.Empty).Trim(),
        Compress = Compress,
        SplitsAfterReadout = SplitsAfterReadout,
        PreviousDays = PreviousDays,
        IntervalSeconds = Math.Clamp(IntervalSeconds, MinIntervalSeconds, MaxIntervalSeconds),
        OnChange = OnChange,
    };
}

/// <summary>
/// The competition on the MOP server (event.db): the id and password the server gave for it, and which affiliation goes
/// as <c>org</c>. Kept with the competition, so another competition never sends into this one's id; the password travels
/// with the .opyx archive.
/// </summary>
public sealed class MopCompetitionSettings
{
    public string CompetitionId { get; set; } = string.Empty;

    public string Password { get; set; } = string.Empty;

    /// <summary>Club or region as the runner's <c>org</c>; null = as the competition's IOF export.</summary>
    public IofOrganisationSource? Organisation { get; set; }

    public MopCompetitionSettings Normalized() => new()
    {
        CompetitionId = (CompetitionId ?? string.Empty).Trim(),
        Password = (Password ?? string.Empty).Trim(),
        Organisation = Organisation,
    };
}
