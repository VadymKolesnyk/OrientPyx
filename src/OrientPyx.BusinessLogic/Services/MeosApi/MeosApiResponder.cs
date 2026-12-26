using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Reflection;
using System.Text;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Models.Mop;
using OrientPyx.BusinessLogic.Services.Mop;

namespace OrientPyx.BusinessLogic.Services.MeosApi;

/// <summary>An answer of the API: the HTTP status, the content type and the UTF-8 body (no BOM).</summary>
public sealed record MeosApiResponse(int StatusCode, string ContentType, byte[] Body)
{
    public const string XmlType = "text/xml; charset=utf-8";
    public const string HtmlType = "text/html; charset=utf-8";
    public const string TextType = "text/plain; charset=utf-8";

    /// <summary>What MeOS puts before every refusal, so a client written for MeOS recognises one.</summary>
    public const string ErrorPrefix = "Error (MeOS): ";

    public string Text => Encoding.UTF8.GetString(Body);

    public static MeosApiResponse Xml(string xml) => new(200, XmlType, Encoding.UTF8.GetBytes(xml));

    public static MeosApiResponse Xml(byte[] xml) => new(200, XmlType, xml);

    public static MeosApiResponse Html(string html) => new(200, HtmlType, Encoding.UTF8.GetBytes(html));

    /// <summary>A refusal in MeOS's words: «Error (MeOS): …» as plain text.</summary>
    public static MeosApiResponse Error(int statusCode, string message) =>
        new(statusCode, TextType, Encoding.UTF8.GetBytes(ErrorPrefix + message));
}

/// <summary>
/// The answers of the MeOS-style API («API для табло»; MeOS <c>restserver.cpp</c> + <c>infoserver.cpp</c>), whatever carries
/// them over HTTP:
/// <list type="bullet">
/// <item>no request parameter: an index page with the links;</item>
/// <item><c>get=iofresult|iofstart[&amp;class=id,id]</c>: the day's IOF XML 3.0 ResultList / StartList through
/// <see cref="IIofExportService"/> (the competition's saved IOF options); <c>class</c> = the class ids of <c>get=class</c>;</item>
/// <item><c>get=competition|class|organization|control|competitor[&amp;class=]|team[&amp;class=]</c>: that part of the day's
/// <c>MOPComplete</c> (<see cref="MopBuilder"/> — the same ids and elements as the MOP output; controls as MeOS's
/// <c>&lt;control id&gt;name&lt;/control&gt;</c>);</item>
/// <item><c>get=status</c>: <c>&lt;status version eventNameId onDatabase eventId/&gt;</c>;</item>
/// <item><c>get=result[&amp;class=&amp;leg=&amp;limit=&amp;type=&amp;preliminary=&amp;allrunners]</c>: MeOS's result list with places
/// (<see cref="MeosResultList"/>); <c>lookup=competitor&amp;card|id|bib|name[&amp;club]=</c>: a runner with splits and their
/// analysis (<see cref="MeosCompetitorLookup"/>). What OrientPyx has no data for (results at a control, result modules,
/// totals, rankings across groups, the runner database) is refused in MeOS's words;</item>
/// <item><c>difference=zero</c>, then <c>difference=&lt;nextdifference&gt;</c>: the whole <c>MOPComplete</c>, then a <c>MOPDiff</c> of
/// what changed since (<see cref="MopDiffer"/>), each naming the next id; nothing changed = an empty <c>MOPDiff</c> with the
/// same id; the same id again repeats its answer; the last <see cref="DifferenceStates"/> chains are kept.</item>
/// </list>
/// The data is the session's competition and day, or <c>event=&lt;identifier&gt;[&amp;day=N]</c>. Answers are cached per bus event
/// number (<see cref="IDataChangeBus.Sequence"/>): a scoreboard polling every second recomputes nothing until something is
/// written, and parallel requests for the same answer share one build. Unknown requests get MeOS's «Error (MeOS): …».
/// </summary>
public sealed class MeosApiResponder(
    ICompetitionEditorService editor,
    IIofExportService iof,
    ISessionService session,
    IEventCatalogService catalog,
    IDataChangeBus bus,
    IWorkspaceMode mode)
{
    /// <summary>How many difference chains (clients) are remembered, as in MeOS.</summary>
    public const int DifferenceStates = 10;

    /// <summary>MeOS's answer to a difference id it does not know.</summary>
    public const string UnknownDifference =
        "Unknown difference state. Use litteral 'zero' (?difference=zero) to get complete competition";

    private const string MopDeclaration = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n\n\n";
    private const int CacheLimit = 256;
    private const int LookupLimit = 64;
    private static readonly TimeSpan LookupLifetime = TimeSpan.FromSeconds(30);
    private static readonly string AppVersion = Assembly.GetEntryAssembly()?.GetName().Version?.ToString(3) ?? "0.0.0";

    // The parameters that pick the data or carry the password — not a request of their own.
    private static readonly string[] Selectors = ["pwd", "event", "day"];

    private static readonly (string Caption, string Query)[] IndexLinks =
    [
        ("Results", "get=iofresult"), ("StartList", "get=iofstart"), ("Competition", "get=competition"),
        ("Classes", "get=class"), ("Organizations", "get=organization"), ("Controls", "get=control"),
        ("Competitors", "get=competitor"), ("Teams", "get=team"), ("Status", "get=status"), ("Difference", "difference=zero"),
        ("Result", "get=result"),
    ];

    private readonly ConcurrentDictionary<string, Lazy<Task<object>>> _cache = new(StringComparer.Ordinal);
    private long _cacheSequence = -1;
    private readonly Dictionary<string, (EventSummary? Summary, DateTime At)> _lookups = new(StringComparer.OrdinalIgnoreCase);
    private readonly SemaphoreSlim _differencesGate = new(1, 1);
    private readonly LinkedList<DifferenceState> _differences = new();

    /// <summary>The answer to one request; <paramref name="query"/> = its parameters (the first value of each).</summary>
    public async Task<MeosApiResponse> RespondAsync(
        IReadOnlyDictionary<string, string> query, MeosApiTexts texts, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentNullException.ThrowIfNull(texts);
        try
        {
            if (query.Keys.All(k => Selectors.Contains(k, StringComparer.OrdinalIgnoreCase)))
                return await IndexAsync(query, texts, cancellationToken);
            if (Value(query, "get") is { } what)
                return await GetAsync(what.Trim().ToLowerInvariant(), query, texts, cancellationToken);
            if (Value(query, "lookup") is { } lookup)
                return await LookupAsync(lookup.Trim().ToLowerInvariant(), query, texts, cancellationToken);
            if (Value(query, "difference") is { } difference)
                return await DifferenceAsync(difference.Trim(), query, texts, cancellationToken);
            return MeosApiResponse.Error(200, "Unknown request");
        }
        catch (MeosApiRefusal refusal)
        {
            return MeosApiResponse.Error(refusal.Status, refusal.Message);
        }
    }

    // ── get=…

    private async Task<MeosApiResponse> GetAsync(
        string what, IReadOnlyDictionary<string, string> query, MeosApiTexts texts, CancellationToken cancellationToken)
    {
        if (what == "status")
            return MeosApiResponse.Xml(MopXml.Document(true, [await StatusAsync(query, cancellationToken)]));
        if (what is not ("iofresult" or "iofstart" or "competition" or "class" or "organization" or "control" or "competitor"
            or "team" or "result"))
            return MeosApiResponse.Error(200, $"Unknown command '{what}'");

        var classes = Selection(Value(query, "class"));
        if (what == "result")
        {
            var asked = MeosResultList.Parse(k => Value(query, k), classes);
            var at = await TargetAsync(query, cancellationToken);
            return MeosApiResponse.Xml(await CachedAsync($"result|{at.Key}|{texts.DayLabel}|{asked.Key}",
                async () => MeosResultList.Build(await DayAsync(at, texts), asked)));
        }

        var target = await TargetAsync(query, cancellationToken);
        if (what is "iofresult" or "iofstart")
            return MeosApiResponse.Xml(await IofAsync(target, what == "iofresult" ? IofListKind.ResultList : IofListKind.StartList, classes, texts));

        var document = await DocumentAsync(target, texts);
        bool InClass(MopBase b) => classes.Count == 0 || classes.Contains(b.Class);
        IEnumerable<string> elements = what switch
        {
            "competition" => [MopXml.Element(document.Competition)],
            "class" => document.Classes.Select(c => MopXml.Element(c)),
            "organization" => document.Organisations.Select(o => MopXml.Element(o)),
            "control" => document.Controls.Select(c => MeosXml.Leaf("control", [("id", Int(c.Id))], c.Name)),
            "competitor" => document.Competitors.Where(c => InClass(c.Base)).Select(c => MopXml.Element(c)),
            _ => document.Teams.Where(t => InClass(t.Base)).Select(t => MopXml.Element(t)),
        };
        return MeosApiResponse.Xml(MopXml.Document(true, elements));
    }

    // MeOS's status: its version, the competition's name id (here the identifier), whether it is shared with other
    // computers (here: this window is the network host) and a number for it.
    private async Task<string> StatusAsync(IReadOnlyDictionary<string, string> query, CancellationToken cancellationToken)
    {
        var competition = string.IsNullOrWhiteSpace(Value(query, "event"))
            ? session.CurrentEvent
            : await CompetitionAsync(Value(query, "event"), cancellationToken);
        var identifier = competition?.Identifier ?? string.Empty;
        return MeosXml.Leaf("status",
        [
            ("version", AppVersion),
            ("eventNameId", identifier),
            ("onDatabase", mode.IsHost ? "1" : "0"),
            ("eventId", Int(competition is null ? 0 : StableId(identifier))),
        ], string.Empty);
    }

    private async Task<byte[]> IofAsync(Target target, IofListKind kind, IReadOnlySet<int> classes, MeosApiTexts texts)
    {
        IReadOnlySet<string>? groups = null;
        if (classes.Count > 0)
        {
            var document = await DocumentAsync(target, texts);
            groups = document.Classes.Where(c => classes.Contains(c.Id)).Select(c => c.Name).ToHashSet(StringComparer.Ordinal);
        }
        var key = $"iof|{target.Key}|{kind}|{string.Join(',', classes.Order())}|{texts.DayLabel}|{texts.LegLabel}";
        return await CachedAsync(key, async () =>
        {
            using (EditorScope.Enter(target.Competition, target.Day))
                return await iof.BuildAsync(new IofExportRequest(kind, [target.Day.Id], texts.DayLabel)
                {
                    Groups = groups,
                    LegLabel = texts.LegLabel,
                    Text = texts.Text,
                });
        });
    }

    // The day's MOP document as the MOP output builds it — the organisation of the competition's IOF settings, every split
    // after a read-out, no previous days — with the data it was built from (places, «Бали», courses).
    private Task<MeosApiDay> DayAsync(Target target, MeosApiTexts texts) =>
        CachedAsync($"mop|{target.Key}|{texts.DayLabel}", async () =>
        {
            using (EditorScope.Enter(target.Competition, target.Day))
            {
                var settings = await editor.GetIofExportSettingsAsync() ?? new IofExportSettings();
                var data = await editor.GetMopExportDataAsync(target.Day.Id, previousDays: false);
                var document = MopBuilder.Build(data, new MopOptions(settings.Organisation, SplitsAfterReadout: true, PreviousDays: false, texts.DayLabel));
                return new MeosApiDay(data, document);
            }
        });

    private async Task<MopDocument> DocumentAsync(Target target, MeosApiTexts texts) => (await DayAsync(target, texts)).Document;

    // ── lookup=…

    // MeOS's lookup=competitor; its runner-database lookups are refused (OrientPyx keeps none). Not cached itself: a
    // speaker screen asks for many cards, and the answer is cheap from the cached day.
    private async Task<MeosApiResponse> LookupAsync(
        string what, IReadOnlyDictionary<string, string> query, MeosApiTexts texts, CancellationToken cancellationToken)
    {
        if (what is "dbcompetitor" or "dbclub")
            throw MeosApiRefusal.NotSupported("lookup=" + what, "OrientPyx keeps no runner database");
        if (what != "competitor")
            return MeosApiResponse.Error(200, $"Unknown command '{what}'");
        var target = await TargetAsync(query, cancellationToken);
        return MeosApiResponse.Xml(MeosCompetitorLookup.Build(await DayAsync(target, texts), k => Value(query, k)));
    }

    // ── difference=…

    private sealed class DifferenceState(int nextId)
    {
        public MopDiffer Differ { get; } = new();
        public string TargetKey { get; set; } = string.Empty;
        public int ThisId { get; set; } = -1;
        public int NextId { get; set; } = nextId;
        public MeosApiResponse? LastAnswer { get; set; }
    }

    private async Task<MeosApiResponse> DifferenceAsync(
        string what, IReadOnlyDictionary<string, string> query, MeosApiTexts texts, CancellationToken cancellationToken)
    {
        var zero = string.Equals(what, "zero", StringComparison.OrdinalIgnoreCase);
        var id = 0;
        if (!zero && !int.TryParse(what, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out id))
            return MeosApiResponse.Error(200, UnknownDifference);

        var target = await TargetAsync(query, cancellationToken);
        var document = await DocumentAsync(target, texts);
        await _differencesGate.WaitAsync(cancellationToken);
        try
        {
            DifferenceState? state;
            if (zero)
            {
                state = new DifferenceState(NewId());
                id = state.NextId;
            }
            else
            {
                state = _differences.FirstOrDefault(s => s.ThisId == id || s.NextId == id);
                if (state is null)
                    return MeosApiResponse.Error(200, UnknownDifference);
                _differences.Remove(state);
            }
            _differences.AddFirst(state); // the most recently used first; the oldest chain is forgotten
            while (_differences.Count > DifferenceStates)
                _differences.RemoveLast();

            if (state.ThisId == id && state.LastAnswer is { } again)
                return again;

            // Another competition or day is another document: the chain starts over with a whole one.
            if (state.TargetKey != target.Key)
            {
                state.Differ.Reset();
                state.TargetKey = target.Key;
            }
            var package = state.Differ.Prepare(document);
            state.Differ.Commit(package);
            if (package.IsEmpty)
                return MeosApiResponse.Xml(MopAnswer(false, state.NextId, []));
            state.ThisId = id;
            state.NextId = NewId();
            state.LastAnswer = MeosApiResponse.Xml(MopAnswer(package.Complete, state.NextId, package.Elements));
            return state.LastAnswer;
        }
        finally
        {
            _differencesGate.Release();
        }
    }

    private int NewId()
    {
        int id;
        do
            id = Random.Shared.Next(1, int.MaxValue);
        while (_differences.Any(s => s.ThisId == id || s.NextId == id));
        return id;
    }

    // <MOPComplete|MOPDiff xmlns nextdifference> around the elements, byte for byte as MopXml writes a document.
    private static string MopAnswer(bool complete, int next, IEnumerable<string> elements)
    {
        var root = complete ? "MOPComplete" : "MOPDiff";
        var sb = new StringBuilder(MopDeclaration)
            .Append('<').Append(root).Append(" xmlns=\"").Append(MopXml.Namespace)
            .Append("\" nextdifference=\"").Append(Int(next)).Append("\">\n");
        foreach (var element in elements)
            sb.Append(element);
        return sb.Append("</").Append(root).Append(">\n").ToString();
    }

    // ── the index page

    private async Task<MeosApiResponse> IndexAsync(
        IReadOnlyDictionary<string, string> query, MeosApiTexts texts, CancellationToken cancellationToken)
    {
        string serving;
        var links = IndexLinks.ToList();
        try
        {
            var target = await TargetAsync(query, cancellationToken);
            serving = $"{target.Competition.Name} — {texts.DayLabel} {target.Day.Number}";
            // The lookup needs a runner: the first with a card, as MeOS's own help page picks one.
            var day = await DayAsync(target, texts);
            if (day.Runners.FirstOrDefault(r => r.Competitor.Card > 0) is { } carded)
                links.Add(("Lookup", "lookup=competitor&card=" + Int(carded.Competitor.Card)));
            else if (day.Runners.FirstOrDefault() is { } first)
                links.Add(("Lookup", "lookup=competitor&id=" + Int(first.Competitor.Id)));
        }
        catch (MeosApiRefusal refusal)
        {
            serving = refusal.Status == 503 ? texts.Caption("NoCompetition") : refusal.Message;
        }

        // A link keeps the password and the competition / day it was opened with.
        var keep = string.Concat(Selectors.Select(k =>
            Value(query, k) is { Length: > 0 } v ? $"&{k}={Uri.EscapeDataString(v)}" : string.Empty));
        string H(string text) => WebUtility.HtmlEncode(text);
        var title = H(texts.Caption("Title"));
        var sb = new StringBuilder()
            .Append("<!DOCTYPE html>\n<html><head><meta charset=\"utf-8\"><title>").Append(title).Append("</title></head>\n<body>\n")
            .Append("<h1>").Append(title).Append("</h1>\n")
            .Append("<p><b>").Append(H(serving)).Append("</b></p>\n<ul>\n");
        foreach (var (caption, link) in links)
            sb.Append("<li><a href=\"").Append(H("/meos?" + link + keep)).Append("\">").Append(H(texts.Caption(caption)))
                .Append("</a> <code>?").Append(H(link)).Append("</code></li>\n");
        sb.Append("</ul>\n<p>").Append(H(texts.Caption("Intro"))).Append("</p>\n<p>").Append(H(texts.Caption("Unsupported")))
            .Append("</p>\n</body></html>\n");
        return MeosApiResponse.Html(sb.ToString());
    }

    // ── which competition and day

    private sealed record Target(EventSummary Competition, EventDay Day)
    {
        public string Key => $"{Competition.FolderPath}|{Day.Id:N}";
    }

    private async Task<Target> TargetAsync(IReadOnlyDictionary<string, string> query, CancellationToken cancellationToken)
    {
        var competition = await CompetitionAsync(Value(query, "event"), cancellationToken);
        var days = await CachedAsync($"days|{competition.FolderPath}", async () =>
        {
            using (EditorScope.Enter(competition, null))
                return (IReadOnlyList<EventDay>)(await editor.GetDaysAsync()).OrderBy(d => d.Number).ToList();
        });
        if (days.Count == 0)
            throw new MeosApiRefusal(404, $"The competition '{competition.Identifier}' has no days");

        if (Value(query, "day") is { } text && text.Trim().Length > 0)
        {
            var named = int.TryParse(text.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var number)
                ? days.FirstOrDefault(d => d.Number == number)
                : null;
            return named is not null
                ? new Target(competition, named)
                : throw new MeosApiRefusal(404, $"Unknown day '{text.Trim()}' (days: {string.Join(", ", days.Select(d => d.Number))})");
        }

        // The window's day for the window's competition, else the first day.
        var open = session.CurrentDay;
        var day = open is not null && session.CurrentEvent is { } current
                  && string.Equals(current.Identifier, competition.Identifier, StringComparison.OrdinalIgnoreCase)
            ? days.FirstOrDefault(d => d.Id == open.Id)
            : null;
        return new Target(competition, day ?? days[0]);
    }

    private async Task<EventSummary> CompetitionAsync(string? identifier, CancellationToken cancellationToken)
    {
        var open = session.CurrentEvent;
        if (string.IsNullOrWhiteSpace(identifier))
            return open ?? throw new MeosApiRefusal(503, "No competition is open in OrientPyx");
        identifier = identifier.Trim();
        if (open is not null && string.Equals(open.Identifier, identifier, StringComparison.OrdinalIgnoreCase))
            return open;
        if (!EventIdentifier.IsValid(identifier))
            throw new MeosApiRefusal(404, $"Unknown competition '{identifier}'");

        (EventSummary? Summary, DateTime At) hit;
        bool known;
        lock (_lookups)
            known = _lookups.TryGetValue(identifier, out hit) && DateTime.UtcNow - hit.At < LookupLifetime;
        var found = known ? hit.Summary : await catalog.FindByIdentifierAsync(identifier, cancellationToken);
        if (!known)
        {
            lock (_lookups)
            {
                if (_lookups.Count >= LookupLimit)
                    _lookups.Clear();
                _lookups[identifier] = (found, DateTime.UtcNow);
            }
        }
        return found ?? throw new MeosApiRefusal(404, $"Unknown competition '{identifier}'");
    }

    // ── cache

    // One build per key and bus event number; a failed build is not kept. Builds do not take the request's token: a
    // client that hangs up must not cancel the answer another one waits for.
    private async Task<T> CachedAsync<T>(string key, Func<Task<T>> build) where T : class
    {
        var sequence = bus.Sequence;
        if (Interlocked.Exchange(ref _cacheSequence, sequence) != sequence || _cache.Count > CacheLimit)
            _cache.Clear();
        var full = $"{sequence}|{key}";
        var entry = _cache.GetOrAdd(full, _ => new Lazy<Task<object>>(async () => await build()));
        try
        {
            return (T)await entry.Value;
        }
        catch
        {
            _cache.TryRemove(new KeyValuePair<string, Lazy<Task<object>>>(full, entry));
            throw;
        }
    }

    // ── helpers

    private static string? Value(IReadOnlyDictionary<string, string> query, string name)
    {
        if (query.TryGetValue(name, out var value))
            return value;
        foreach (var (key, v) in query)
            if (string.Equals(key, name, StringComparison.OrdinalIgnoreCase))
                return v;
        return null;
    }

    // MeOS's getSelection: ids separated by «,» or «;»; anything not a positive number is ignored.
    private static IReadOnlySet<int> Selection(string? text) =>
        (text ?? string.Empty).Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(s => int.TryParse(s, NumberStyles.None, CultureInfo.InvariantCulture, out var id) ? id : 0)
            .Where(id => id > 0)
            .ToHashSet();

    // A number for the competition that stays the same everywhere (FNV-1a of the identifier, 31 bits, never 0).
    private static int StableId(string identifier)
    {
        var hash = 2166136261;
        foreach (var b in Encoding.UTF8.GetBytes(identifier.ToUpperInvariant()))
        {
            hash ^= b;
            hash *= 16777619;
        }
        var id = (int)(hash & 0x7FFFFFFF);
        return id == 0 ? 1 : id;
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);
}
