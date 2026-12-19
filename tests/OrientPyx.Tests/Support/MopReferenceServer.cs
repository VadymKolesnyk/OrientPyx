using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using OrientPyx.DataAccess.Network;

namespace OrientPyx.Tests.Support;

/// <summary>
/// A strict MOP 2.0 receiver in memory. It stores what MeOS's reference server stores (melin.nu «mop.zip»:
/// <c>update.php</c> / <c>zipupdate.php</c> + <c>functions.php</c>): a <c>MOPComplete</c> clears every table of the
/// competition but the competition row, each element is an upsert, a <c>cls</c> replaces its controls only when it has
/// <c>radio</c>, a <c>cmp</c> replaces its splits only when it has <c>&lt;radio&gt;</c> and its total only when it has
/// <c>&lt;input&gt;</c>, a <c>tm</c> its members only with <c>&lt;r&gt;</c>, a delete removes the row and leaves its splits
/// (so a re-added runner without <c>&lt;radio&gt;</c> shows the old ones, as there). On top of that it refuses anything MeOS
/// itself never writes: an unknown element or attribute, a missing one MeOS always writes, a malformed number or list, a
/// status outside the MOP table, elements out of MeOS's order, a delete in a <c>MOPComplete</c>, a total status better
/// than the runner's own. <see cref="CheckReferences"/> checks the links once a send is through. The views compute
/// what a MOP site shows (the protocol PDF: sort by (status, time), place the OK ones, equal time = equal place).
/// </summary>
public sealed class MopReferenceDatabase
{
    public const string Namespace = "http://www.melin.nu/mop";

    /// <summary>The MOP status codes (PDF «Notes»).</summary>
    public static readonly IReadOnlySet<int> StatusCodes = new HashSet<int> { 0, 1, 2, 3, 4, 5, 6, 15, 20, 21, 99 };

    public sealed record CompetitionRow(string Name, string Date, string Organizer, string Homepage, string ZeroTime);

    public sealed record ControlRow(string Name, bool Offline);

    public sealed record ClassRow(string Name, int Ord, int Length);

    public sealed record BaseRow(string Name, int Org, int Cls, int Stat, bool Prel, int St, int Rt, string Bib);

    public sealed record CompetitorRow(BaseRow Base, int? Card, int It, int Tstat);

    public CompetitionRow? Competition { get; private set; }
    public SortedDictionary<int, ControlRow> Controls { get; } = [];
    public SortedDictionary<int, ClassRow> Classes { get; } = [];
    public SortedDictionary<int, IReadOnlyList<IReadOnlyList<int>>> ClassControls { get; } = [];
    public SortedDictionary<int, string> Organisations { get; } = [];
    public SortedDictionary<int, CompetitorRow> Competitors { get; } = [];
    public SortedDictionary<int, IReadOnlyList<(int Control, int Time)>> Radio { get; } = [];
    public SortedDictionary<int, BaseRow> Teams { get; } = [];
    public SortedDictionary<int, IReadOnlyList<IReadOnlyList<int>>> TeamMembers { get; } = [];

    /// <summary>Documents applied (complete ones counted apart).</summary>
    public int Documents { get; private set; }
    public int CompleteDocuments { get; private set; }

    // ---- parsing (strict)

    /// <summary>A POST body as the reference server reads it: UTF-8 (invalid bytes refused), no DTD, an XML 1.0
    /// declaration naming UTF-8.</summary>
    public static XDocument Parse(byte[] body)
    {
        string text;
        try
        {
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(body);
        }
        catch (DecoderFallbackException ex)
        {
            throw new MopProtocolException("not UTF-8: " + ex.Message);
        }
        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
            using var reader = XmlReader.Create(new StringReader(text.TrimStart((char)0xFEFF)), settings);
            var doc = XDocument.Load(reader);
            if (doc.Declaration is not { Version: "1.0" } d || !string.Equals(d.Encoding, "UTF-8", StringComparison.OrdinalIgnoreCase))
                throw new MopProtocolException("the declaration is not <?xml version=\"1.0\" encoding=\"UTF-8\"?>");
            return doc;
        }
        catch (XmlException ex)
        {
            throw new MopProtocolException("not well-formed XML: " + ex.Message);
        }
    }

    // The order MeOS writes a document in: the deletes (org, tm, cmp), then competition, ctrl, cls, org, tm, cmp.
    private static int Rank(XElement e) => (e.Name.LocalName, IsDelete(e)) switch
    {
        ("org", true) => 0,
        ("tm", true) => 1,
        ("cmp", true) => 2,
        ("competition", _) => 3,
        ("ctrl", _) => 4,
        ("cls", _) => 5,
        ("org", _) => 6,
        ("tm", _) => 7,
        ("cmp", _) => 8,
        _ => throw new MopProtocolException($"unknown element <{e.Name.LocalName}>")
    };

    private static bool IsDelete(XElement e) => e.Attribute("delete") is not null;

    /// <summary>Applies one document (the root of <paramref name="doc"/>). <paramref name="api"/> = an answer of the MeOS
    /// API's <c>difference=</c>, whose root also carries <c>nextdifference</c>.</summary>
    public void Apply(XDocument doc, bool api = false)
    {
        var root = doc.Root ?? throw new MopProtocolException("no root");
        if (root.Name.NamespaceName != Namespace)
            throw new MopProtocolException($"root namespace «{root.Name.NamespaceName}»");
        var complete = root.Name.LocalName switch
        {
            "MOPComplete" => true,
            "MOPDiff" => false,
            _ => throw new MopProtocolException("Unknown data") // update.php: die("Unknown data")
        };
        foreach (var a in root.Attributes().Where(a => !a.IsNamespaceDeclaration))
            if (!(api && a.Name.LocalName == "nextdifference" && Regex.IsMatch(a.Value, "^[0-9]+$")))
                throw new MopProtocolException($"root attribute {a.Name}");
        NoText(root);

        var children = root.Elements().ToList();
        if (children.Any(c => c.Name.NamespaceName != Namespace))
            throw new MopProtocolException("an element outside the MOP namespace");
        if (complete && (children.Count == 0 || children[0].Name.LocalName != "competition"))
            throw new MopProtocolException("a MOPComplete starts with <competition>");
        var last = -1;
        var seen = new HashSet<(string, string)>();
        foreach (var c in children)
        {
            var rank = Rank(c);
            if (rank < last)
                throw new MopProtocolException($"<{c.Name.LocalName}> out of MeOS's order");
            last = rank;
            if (complete && IsDelete(c))
                throw new MopProtocolException("a delete in a MOPComplete");
            if (!seen.Add((c.Name.LocalName + (IsDelete(c) ? "-" : ""), (string?)c.Attribute("id") ?? "")))
                throw new MopProtocolException($"<{c.Name.LocalName} id=\"{(string?)c.Attribute("id")}\"> twice in one document");
        }

        if (complete)
        {
            // functions.php clearCompetition: every table but mopCompetition.
            Controls.Clear(); Classes.Clear(); ClassControls.Clear(); Organisations.Clear();
            Competitors.Clear(); Radio.Clear(); Teams.Clear(); TeamMembers.Clear();
            CompleteDocuments++;
        }
        foreach (var c in children)
        {
            switch (c.Name.LocalName)
            {
                case "competition": ApplyCompetition(c); break;
                case "ctrl": ApplyControl(c); break;
                case "cls": ApplyClass(c); break;
                case "org": ApplyOrganisation(c); break;
                case "cmp": ApplyCompetitor(c); break;
                case "tm": ApplyTeam(c); break;
            }
        }
        Documents++;
    }

    private void ApplyCompetition(XElement e)
    {
        Only(e, "date", "organizer", "homepage", "zerotime");
        NoChildren(e);
        var date = Required(e, "date");
        if (!DateOnly.TryParseExact(date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new MopProtocolException($"date «{date}»");
        var zero = Required(e, "zerotime");
        if (!TimeOnly.TryParseExact(zero, "HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            throw new MopProtocolException($"zerotime «{zero}»");
        Competition = new CompetitionRow(e.Value, date, Required(e, "organizer"), Required(e, "homepage"), zero);
    }

    private void ApplyControl(XElement e)
    {
        Only(e, "id", "offline");
        NoChildren(e);
        var id = Int(e, "id", min: 1)!.Value;
        if (e.Attribute("offline") is { } offline && offline.Value != "true")
            throw new MopProtocolException("ctrl offline=" + offline.Value);
        Controls[id] = new ControlRow(e.Value, e.Attribute("offline") is not null);
    }

    private void ApplyClass(XElement e)
    {
        Only(e, "id", "ord", "radio", "crs", "maps", "len", "climb");
        NoChildren(e);
        var id = Int(e, "id", min: 1)!.Value;
        var ord = Int(e, "ord")!.Value;
        Int(e, "maps", min: 1, required: false);
        Int(e, "climb", min: 1, required: false);
        if (e.Attribute("crs") is { } crs && !Regex.IsMatch(crs.Value, "^[0-9]+(,[0-9]+)*$"))
            throw new MopProtocolException("cls crs=" + crs.Value);
        Classes[id] = new ClassRow(e.Value, ord, Int(e, "len", min: 1, required: false) ?? 0);
        // functions.php processClass: the class's controls are replaced only when the attribute is there.
        if (e.Attribute("radio") is { } radio)
            ClassControls[id] = Legs(radio.Value, "cls radio", allowEmptyLeg: true);
        else
            throw new MopProtocolException("cls without radio (MeOS always writes it)");
    }

    private void ApplyOrganisation(XElement e)
    {
        var id = Int(e, "id", min: 1)!.Value;
        if (IsDelete(e))
        {
            Deleted(e);
            Organisations.Remove(id);
            return;
        }
        Only(e, "id", "nat");
        NoChildren(e);
        if (e.Attribute("nat") is { } nat && !Regex.IsMatch(nat.Value, "^[A-Z]{3}$"))
            throw new MopProtocolException("org nat=" + nat.Value);
        Organisations[id] = e.Value;
    }

    private void ApplyCompetitor(XElement e)
    {
        var id = Int(e, "id", min: 1)!.Value;
        if (IsDelete(e))
        {
            Deleted(e);
            Competitors.Remove(id); // functions.php leaves mopRadio
            return;
        }
        Only(e, "id", "card", "competing");
        NoText(e);
        if (e.Attribute("competing") is { } competing && competing.Value != "true")
            throw new MopProtocolException("cmp competing=" + competing.Value);
        var parts = e.Elements().Select(x => x.Name.LocalName).ToList();
        if (parts.Count == 0 || parts[0] != "base" || parts.Skip(1).Except(["radio", "input"]).Any()
            || parts.Count(p => p == "radio") > 1 || parts.Count(p => p == "input") > 1
            || parts.IndexOf("input") is var i && i >= 0 && parts.IndexOf("radio") > i)
            throw new MopProtocolException($"cmp {id}: children {string.Join(",", parts)} (MeOS: base, radio?, input?)");

        var b = Base(e.Element(XName.Get("base", Namespace))!, team: false);
        Competitors.TryGetValue(id, out var before);
        var it = before?.It ?? 0;
        var tstat = before?.Tstat ?? 0;
        if (e.Element(XName.Get("input", Namespace)) is { } input)
        {
            Only(input, "it", "tstat");
            NoChildren(input);
            if (input.Value.Length > 0)
                throw new MopProtocolException("input with text");
            it = Int(input, "it", min: 0)!.Value;
            tstat = Status(input, "tstat");
            if (tstat < b.Stat)
                throw new MopProtocolException($"cmp {id}: tstat {tstat} better than its own stat {b.Stat}");
        }
        var card = Int(e, "card", min: 0, required: false) ?? before?.Card;
        Competitors[id] = new CompetitorRow(b, card, it, tstat);

        if (e.Element(XName.Get("radio", Namespace)) is { } radio)
        {
            if (radio.HasAttributes || radio.HasElements || !Regex.IsMatch(radio.Value, "^[0-9]+,[0-9]+(;[0-9]+,[0-9]+)*$"))
                throw new MopProtocolException($"cmp {id}: radio «{radio.Value}»");
            var splits = radio.Value.Split(';').Select(p => p.Split(','))
                .Select(p => (Control: int.Parse(p[0], CultureInfo.InvariantCulture), Time: int.Parse(p[1], CultureInfo.InvariantCulture)))
                .ToList();
            if (splits.Any(s => s.Control <= 0 || s.Time <= 0) || splits.Select(s => s.Control).Distinct().Count() != splits.Count)
                throw new MopProtocolException($"cmp {id}: radio «{radio.Value}»");
            Radio[id] = splits;
        }
    }

    private void ApplyTeam(XElement e)
    {
        var id = Int(e, "id", min: 1)!.Value;
        if (IsDelete(e))
        {
            Deleted(e);
            Teams.Remove(id); // functions.php leaves mopTeamMember
            return;
        }
        Only(e, "id");
        NoText(e);
        var parts = e.Elements().Select(x => x.Name.LocalName).ToList();
        if (!parts.SequenceEqual(["base", "r"]))
            throw new MopProtocolException($"tm {id}: children {string.Join(",", parts)} (MeOS: base, r)");
        Teams[id] = Base(e.Element(XName.Get("base", Namespace))!, team: true);
        var r = e.Element(XName.Get("r", Namespace))!;
        if (r.HasAttributes || r.HasElements)
            throw new MopProtocolException($"tm {id}: r");
        TeamMembers[id] = Legs(r.Value, $"tm {id} r", allowEmptyLeg: false);
    }

    private static BaseRow Base(XElement e, bool team)
    {
        if (team)
            Only(e, "org", "cls", "stat", "prel", "st", "rt", "bib", "nat");
        else
            Only(e, "org", "cls", "stat", "prel", "st", "rt", "crs", "bib", "nat");
        NoChildren(e);
        var stat = Status(e, "stat");
        var rt = Int(e, "rt", min: 0)!.Value;
        var prel = e.Attribute("prel") is { } p
            ? p.Value == "true" ? true : throw new MopProtocolException("prel=" + p.Value)
            : false;
        if (prel && !(stat == 1 && rt > 0))
            throw new MopProtocolException($"prel with stat {stat}, rt {rt} (MeOS: only a time with no status)");
        if (stat == 0 && rt > 0)
            throw new MopProtocolException($"«{e.Value}»: stat 0 with rt {rt} (MeOS sends it as OK prel)");
        if (stat == 15 && rt == 0)
            throw new MopProtocolException($"«{e.Value}»: stat 15 without a time (MeOS sends it as 0)");
        if (stat == 1 && rt == 0)
            throw new MopProtocolException($"«{e.Value}»: OK without a time");
        if (e.Attribute("bib") is { Value.Length: 0 })
            throw new MopProtocolException("an empty bib (MeOS leaves it out)");
        return new BaseRow(e.Value, Int(e, "org", min: 0)!.Value, Int(e, "cls", min: 1)!.Value, stat, prel,
            Int(e, "st", min: -1)!.Value, rt, (string?)e.Attribute("bib") ?? string.Empty);
    }

    private static IReadOnlyList<IReadOnlyList<int>> Legs(string text, string what, bool allowEmptyLeg)
    {
        var leg = allowEmptyLeg ? "([0-9]+(,[0-9]+)*)?" : "[0-9]+(,[0-9]+)*";
        if (!(allowEmptyLeg && text.Length == 0) && !Regex.IsMatch(text, $"^{leg}(;{leg})*$"))
            throw new MopProtocolException($"{what} «{text}»");
        return text.Split(';').Select(l => (IReadOnlyList<int>)(l.Length == 0
            ? []
            : l.Split(',').Select(x => int.Parse(x, CultureInfo.InvariantCulture)).ToList())).ToList();
    }

    private static void Deleted(XElement e)
    {
        if (e.Attribute("delete")!.Value != "true" || e.Attributes().Count() != 2 || e.HasElements || e.Value.Trim().Length > 0)
            throw new MopProtocolException($"a delete must be <{e.Name.LocalName} id=\"N\" delete=\"true\"></{e.Name.LocalName}>");
    }

    private static void Only(XElement e, params string[] names)
    {
        foreach (var a in e.Attributes())
            if (a.Name.Namespace != XNamespace.None || !names.Contains(a.Name.LocalName))
                throw new MopProtocolException($"<{e.Name.LocalName}> attribute «{a.Name}»");
    }

    private static void NoChildren(XElement e)
    {
        if (e.HasElements)
            throw new MopProtocolException($"<{e.Name.LocalName}> has child elements");
    }

    private static void NoText(XElement e)
    {
        if (e.Nodes().OfType<XText>().Any(t => t.Value.Trim().Length > 0))
            throw new MopProtocolException($"<{e.Name.LocalName}> has text");
    }

    private static string Required(XElement e, string name) =>
        (string?)e.Attribute(name) ?? throw new MopProtocolException($"<{e.Name.LocalName}> without {name}");

    private static int? Int(XElement e, string name, int min = int.MinValue, bool required = true)
    {
        if (e.Attribute(name) is not { } a)
            return required ? throw new MopProtocolException($"<{e.Name.LocalName}> without {name}") : null;
        if (!Regex.IsMatch(a.Value, "^-?[0-9]+$") || !int.TryParse(a.Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) || v < min)
            throw new MopProtocolException($"<{e.Name.LocalName} {name}=\"{a.Value}\">");
        return v;
    }

    private static int Status(XElement e, string name)
    {
        var v = Int(e, name)!.Value;
        return StatusCodes.Contains(v) ? v : throw new MopProtocolException($"<{e.Name.LocalName} {name}=\"{v}\"> is no MOP status");
    }

    // ---- once a send is through

    /// <summary>Every link resolves: classes and clubs of competitors and teams, the controls of classes and splits, team
    /// members (each runner in one team at most); no club nobody uses (MeOS sends only the used ones).</summary>
    public void CheckReferences()
    {
        foreach (var (id, c) in Competitors)
        {
            if (!Classes.ContainsKey(c.Base.Cls))
                throw new MopProtocolException($"cmp {id}: unknown cls {c.Base.Cls}");
            if (c.Base.Org != 0 && !Organisations.ContainsKey(c.Base.Org))
                throw new MopProtocolException($"cmp {id}: unknown org {c.Base.Org}");
            foreach (var (control, _) in Radio.GetValueOrDefault(id) ?? [])
                if (!Controls.ContainsKey(control))
                    throw new MopProtocolException($"cmp {id}: split at unknown ctrl {control}");
        }
        var members = new HashSet<int>();
        foreach (var (id, t) in Teams)
        {
            if (!Classes.ContainsKey(t.Cls))
                throw new MopProtocolException($"tm {id}: unknown cls {t.Cls}");
            if (t.Org != 0 && !Organisations.ContainsKey(t.Org))
                throw new MopProtocolException($"tm {id}: unknown org {t.Org}");
            foreach (var member in TeamMembers[id].SelectMany(l => l).Where(m => m != 0))
            {
                if (!Competitors.ContainsKey(member))
                    throw new MopProtocolException($"tm {id}: unknown member {member}");
                if (!members.Add(member))
                    throw new MopProtocolException($"cmp {member} in two teams");
            }
        }
        foreach (var (id, legs) in ClassControls.Where(c => Classes.ContainsKey(c.Key)))
            foreach (var control in legs.SelectMany(l => l))
                if (!Controls.ContainsKey(control))
                    throw new MopProtocolException($"cls {id}: unknown ctrl {control}");
        var used = Competitors.Values.Select(c => c.Base.Org).Concat(Teams.Values.Select(t => t.Org)).ToHashSet();
        foreach (var id in Organisations.Keys)
            if (!used.Contains(id))
                throw new MopProtocolException($"org {id} is used by nobody");
    }

    /// <summary>Every table as text, to compare two receivers.</summary>
    public string Dump()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"competition {Competition}");
        foreach (var (id, c) in Controls) sb.AppendLine($"ctrl {id} {c}");
        foreach (var (id, c) in Classes) sb.AppendLine($"cls {id} {c} radio={Text(ClassControls.GetValueOrDefault(id))}");
        foreach (var (id, o) in Organisations) sb.AppendLine($"org {id} {o}");
        foreach (var (id, t) in Teams) sb.AppendLine($"tm {id} {t} r={Text(TeamMembers.GetValueOrDefault(id))}");
        foreach (var (id, c) in Competitors)
            sb.AppendLine($"cmp {id} {c} radio={string.Join(';', (Radio.GetValueOrDefault(id) ?? []).Select(r => $"{r.Control},{r.Time}"))}");
        return sb.ToString();
        static string Text(IReadOnlyList<IReadOnlyList<int>>? legs) =>
            legs is null ? "-" : string.Join(';', legs.Select(l => string.Join(',', l)));
    }

    // ---- what a MOP site shows

    /// <summary>One line of a list: the place and the gap to the first only for an OK result.</summary>
    public sealed record Line(int Id, string Name, string Org, int Stat, int Time, int? Place, int? Gap);

    /// <summary>The classes in the order a site lists them: by <c>ord</c>, then id (show.php: ORDER BY ord).</summary>
    public IReadOnlyList<int> ClassOrder() =>
        Classes.OrderBy(c => c.Value.Ord).ThenBy(c => c.Key).Select(c => c.Key).ToList();

    public string OrgName(int org) => Organisations.GetValueOrDefault(org) ?? string.Empty;

    /// <summary>The finish list of a class (show.php, no teams): status &gt; 0, by (status, time, id).</summary>
    public IReadOnlyList<Line> Results(int cls) => Placed(Competitors
        .Where(c => c.Value.Base.Cls == cls && c.Value.Base.Stat > 0)
        .Select(c => (c.Key, c.Value.Base.Name, OrgName(c.Value.Base.Org), c.Value.Base.Stat, c.Value.Base.Rt)));

    /// <summary>The team list of a class: status &gt; 0, by (status, time, id).</summary>
    public IReadOnlyList<Line> TeamResults(int cls) => Placed(Teams
        .Where(t => t.Value.Cls == cls && t.Value.Stat > 0)
        .Select(t => (t.Key, t.Value.Name, OrgName(t.Value.Org), t.Value.Stat, t.Value.Rt)));

    /// <summary>The totals after this race (input + own, PDF: «use total status and input time plus running time»): runners
    /// of the class with a total status, by (total status, input + time).</summary>
    public IReadOnlyList<Line> Totals(int cls) => Placed(Competitors
        .Where(c => c.Value.Base.Cls == cls && c.Value.Tstat > 0)
        .Select(c => (c.Key, c.Value.Base.Name, OrgName(c.Value.Base.Org), c.Value.Tstat,
            c.Value.Tstat == 1 ? c.Value.It + c.Value.Base.Rt : 0)));

    /// <summary>A runner's splits as (control name, time).</summary>
    public IReadOnlyList<(string Control, int Time)> Splits(int cmp) =>
        (Radio.GetValueOrDefault(cmp) ?? [])
        .Select(s => (Controls.TryGetValue(s.Control, out var c) ? c.Name : "?" + s.Control, s.Time)).ToList();

    private static List<Line> Placed(IEnumerable<(int Id, string Name, string Org, int Stat, int Time)> rows)
    {
        var lines = new List<Line>();
        int? best = null, last = null, place = null;
        var count = 0;
        foreach (var r in rows.OrderBy(r => r.Stat).ThenBy(r => r.Time).ThenBy(r => r.Id))
        {
            count++;
            if (r.Stat != 1)
            {
                lines.Add(new Line(r.Id, r.Name, r.Org, r.Stat, r.Time, null, null));
                continue;
            }
            best ??= r.Time;
            if (r.Time != last)
            {
                place = count;
                last = r.Time;
            }
            lines.Add(new Line(r.Id, r.Name, r.Org, r.Stat, r.Time, place, r.Time - best));
        }
        return lines;
    }
}

/// <summary>A document the reference receiver refuses.</summary>
public sealed class MopProtocolException(string message) : Exception(message);

/// <summary>
/// MeOS's reference MOP server on a local port: <c>/update.php</c> (no zip — a body starting with «P» is answered
/// <c>NOZIP</c>) and <c>/zipupdate.php</c> (the first zip entry is read). The headers as the PHP reads them:
/// <c>competition</c> as PHP's <c>(int)</c> (not &gt; 0 → <c>BADCMP</c>), <c>pwd</c> compared with the password
/// (<c>BADPWD</c>). Each competition id has its own <see cref="MopReferenceDatabase"/>. A document it refuses is answered
/// <c>ERROR</c> and kept in <see cref="Errors"/>; <see cref="FailNext"/> answers queued statuses before reading anything.
/// Every request is kept in <see cref="Posts"/>.
/// </summary>
public sealed class MopReferenceServer : IAsyncDisposable
{
    public sealed record Post(
        string Path, string Competition, string Password, string ContentType, string UserAgent, byte[] Body, byte[] Document,
        bool Zipped, string Root, int Elements, string Status);

    private readonly object _gate = new();
    private readonly Dictionary<int, MopReferenceDatabase> _databases = [];
    private WebApplication? _app;

    public string Password { get; }

    public int Port { get; private set; }

    public List<Post> Posts { get; } = [];

    public List<string> Errors { get; } = [];

    public Queue<string> FailNext { get; } = new();

    private MopReferenceServer(string password) => Password = password;

    public static async Task<MopReferenceServer> StartAsync(string password = "meos")
    {
        var server = new MopReferenceServer(password);
        var (app, port) = await LocalPortBinder.StartAsync(server.Build, 0, 1, CancellationToken.None);
        server._app = app;
        server.Port = port;
        return server;
    }

    public string Url(bool zip = true) => $"http://127.0.0.1:{Port}/{(zip ? "zipupdate.php" : "update.php")}";

    public MopReferenceDatabase Database(int competition)
    {
        lock (_gate)
            return _databases.TryGetValue(competition, out var db) ? db : _databases[competition] = new MopReferenceDatabase();
    }

    /// <summary>The posts since <paramref name="from"/>.</summary>
    public IReadOnlyList<Post> PostsFrom(int from)
    {
        lock (_gate)
            return Posts.Skip(from).ToList();
    }

    private WebApplication Build(int port)
    {
        var builder = WebApplication.CreateEmptyBuilder(new WebApplicationOptions());
        builder.Logging.ClearProviders();
        builder.WebHost.UseKestrelCore();
        builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, port));
        var app = builder.Build();
        app.Run(HandleAsync);
        return app;
    }

    private async Task HandleAsync(HttpContext http)
    {
        using var buffer = new MemoryStream();
        await http.Request.Body.CopyToAsync(buffer);
        var body = buffer.ToArray();
        var path = http.Request.Path.Value ?? string.Empty;
        var competition = http.Request.Headers["competition"].ToString();
        var pwd = http.Request.Headers["pwd"].ToString();
        var (status, document, root, elements) = Handle(path, competition, pwd, body);
        lock (_gate)
            Posts.Add(new Post(path, competition, pwd, http.Request.ContentType ?? string.Empty,
                http.Request.Headers.UserAgent.ToString(), body, document, body.Length > 0 && body[0] == (byte)'P', root,
                elements, status));
        if (status == "Unknown data")
        {
            await http.Response.WriteAsync("Unknown data");
            return;
        }
        http.Response.ContentType = "text/xml";
        await http.Response.WriteAsync($"<?xml version=\"1.0\"?><MOPStatus status=\"{status}\"></MOPStatus>");
    }

    private (string Status, byte[] Document, string Root, int Elements) Handle(string path, string competition, string pwd, byte[] body)
    {
        lock (_gate)
        {
            if (FailNext.TryDequeue(out var failure))
                return (failure, body, string.Empty, 0);
        }
        var cid = PhpInt(competition);
        if (!(cid > 0))
            return ("BADCMP", body, string.Empty, 0);
        if (pwd != Password)
            return ("BADPWD", body, string.Empty, 0);

        var document = body;
        if (body.Length > 0 && body[0] == (byte)'P') // «Zip starts with 'PK'»
        {
            if (!path.EndsWith("zipupdate.php", StringComparison.Ordinal))
                return ("NOZIP", body, string.Empty, 0);
            try
            {
                using var zip = new ZipArchive(new MemoryStream(body));
                var entry = zip.Entries.FirstOrDefault();
                if (entry is null)
                    return ("ERROR", body, string.Empty, 0);
                using var stream = entry.Open();
                using var copy = new MemoryStream();
                stream.CopyTo(copy);
                document = copy.ToArray();
            }
            catch (InvalidDataException)
            {
                return ("ERROR", body, string.Empty, 0);
            }
        }

        try
        {
            var doc = MopReferenceDatabase.Parse(document);
            lock (_gate)
                Database(cid).Apply(doc);
            return ("OK", document, doc.Root!.Name.LocalName, doc.Root.Elements().Count());
        }
        catch (MopProtocolException ex)
        {
            lock (_gate)
                Errors.Add(ex.Message);
            return (ex.Message == "Unknown data" ? "Unknown data" : "ERROR", document, string.Empty, 0);
        }
    }

    // PHP's (int)"…": leading white space, a sign, the digits up to the first other character; nothing → 0.
    private static int PhpInt(string text)
    {
        var m = Regex.Match(text, @"^\s*([+-]?[0-9]+)");
        return m.Success && int.TryParse(m.Groups[1].Value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out var v) ? v : 0;
    }

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
            await _app.DisposeAsync();
    }
}
