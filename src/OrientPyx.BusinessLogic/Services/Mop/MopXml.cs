using System.Globalization;
using System.Text;
using OrientPyx.BusinessLogic.Models.Mop;

namespace OrientPyx.BusinessLogic.Services.Mop;

/// <summary>
/// Writes MOP 2.0 XML byte for byte as MeOS does (<c>xmlparser</c>): one element per line, no indentation, attributes in
/// MeOS's order, an empty value as <c>&lt;x …/&gt;</c>, a nested element as an open tag, its children and the close tag,
/// and MeOS's escaping (<c>&amp; &lt; &gt; "</c> and line breaks as <c>&amp;#10;</c> / <c>&amp;#13;</c>). Each top-level
/// element is one string, so the <see cref="MopDiffer"/> can compare and resend them one by one. Pure — no IO.
/// </summary>
public static class MopXml
{
    public const string Namespace = "http://www.melin.nu/mop";

    /// <summary>The declaration and the two blank lines MeOS starts a file with.</summary>
    private const string Declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n\n\n";

    /// <summary>A whole document: <c>&lt;MOPComplete&gt;</c> (<paramref name="complete"/>) or <c>&lt;MOPDiff&gt;</c> around
    /// the elements.</summary>
    public static string Document(bool complete, IEnumerable<string> elements)
    {
        ArgumentNullException.ThrowIfNull(elements);
        var root = complete ? "MOPComplete" : "MOPDiff";
        var sb = new StringBuilder(Declaration);
        sb.Append('<').Append(root).Append(" xmlns=\"").Append(Namespace).Append("\">\n");
        foreach (var element in elements)
            sb.Append(element);
        sb.Append("</").Append(root).Append(">\n");
        return sb.ToString();
    }

    /// <summary>Every top-level element of a complete document, keyed by (kind, id), in MeOS's order: the competition,
    /// then controls, classes, organisations, teams and competitors, each by id.</summary>
    public static IReadOnlyList<(MopKey Key, string Xml)> Elements(MopDocument document)
    {
        ArgumentNullException.ThrowIfNull(document);
        var list = new List<(MopKey, string)> { (new MopKey(MopKind.Competition, 0), Element(document.Competition)) };
        list.AddRange(document.Controls.Select(c => (new MopKey(MopKind.Control, c.Id), Element(c))));
        list.AddRange(document.Classes.Select(c => (new MopKey(MopKind.Class, c.Id), Element(c))));
        list.AddRange(document.Organisations.Select(o => (new MopKey(MopKind.Organisation, o.Id), Element(o))));
        list.AddRange(document.Teams.Select(t => (new MopKey(MopKind.Team, t.Id), Element(t))));
        list.AddRange(document.Competitors.Select(c => (new MopKey(MopKind.Competitor, c.Id), Element(c))));
        return list;
    }

    public static string Element(MopCompetition c) => Leaf("competition",
        [("date", c.Date), ("organizer", c.Organizer), ("homepage", c.Homepage), ("zerotime", c.ZeroTime)], c.Name);

    public static string Element(MopControl c) => Leaf("ctrl", [("id", Int(c.Id)), ("offline", "true")], c.Name);

    public static string Element(MopClass c)
    {
        var attributes = new List<(string, string)>
        {
            ("id", Int(c.Id)),
            ("ord", Int(c.Order)),
            ("radio", string.Join(';', c.Radio.Select(leg => string.Join(',', leg.Select(Int))))),
        };
        if (c.Length > 0)
            attributes.Add(("len", Int(c.Length)));
        return Leaf("cls", attributes, c.Name);
    }

    public static string Element(MopOrganisation o) => Leaf("org", [("id", Int(o.Id))], o.Name);

    public static string Element(MopCompetitor c)
    {
        var sb = new StringBuilder();
        Open(sb, "cmp", [("id", Int(c.Id)), ("card", Int(c.Card))]);
        sb.Append(Base(c.Base));
        if (c.Radio.Count > 0)
            sb.Append(Leaf("radio", [], string.Join(';', c.Radio.Select(r => $"{Int(r.Control)},{Int(r.Time)}"))));
        sb.Append(Leaf("input", [("it", Int(c.InputTime)), ("tstat", Int((int)c.InputStatus))], string.Empty));
        return sb.Append("</cmp>\n").ToString();
    }

    public static string Element(MopTeam t)
    {
        var sb = new StringBuilder();
        Open(sb, "tm", [("id", Int(t.Id))]);
        sb.Append(Base(t.Base));
        sb.Append(Leaf("r", [], string.Join(';', t.Legs.Select(Int))));
        return sb.Append("</tm>\n").ToString();
    }

    /// <summary>The removal of an entity in a <c>&lt;MOPDiff&gt;</c>: <c>&lt;cmp id="N" delete="true"&gt;&lt;/cmp&gt;</c>, as
    /// MeOS writes it.</summary>
    public static string Delete(MopKey key)
    {
        var tag = Tag(key.Kind);
        var sb = new StringBuilder();
        Open(sb, tag, [("id", Int(key.Id)), ("delete", "true")]);
        return sb.Append("</").Append(tag).Append(">\n").ToString();
    }

    /// <summary>The element name of a kind.</summary>
    public static string Tag(MopKind kind) => kind switch
    {
        MopKind.Competition => "competition",
        MopKind.Control => "ctrl",
        MopKind.Class => "cls",
        MopKind.Organisation => "org",
        MopKind.Team => "tm",
        _ => "cmp"
    };

    private static string Base(MopBase b)
    {
        var attributes = new List<(string, string)>
        {
            ("org", Int(b.Organisation)),
            ("cls", Int(b.Class)),
            ("stat", Int((int)b.Status)),
        };
        if (b.Preliminary)
            attributes.Add(("prel", "true"));
        attributes.Add(("st", Int(b.Start)));
        attributes.Add(("rt", Int(b.RunningTime)));
        if (b.Bib.Length > 0)
            attributes.Add(("bib", b.Bib));
        return Leaf("base", attributes, b.Name);
    }

    // <tag a="…">value</tag>, or <tag a="…"/> with no value.
    private static string Leaf(string tag, IEnumerable<(string Name, string Value)> attributes, string value)
    {
        var sb = new StringBuilder().Append('<').Append(tag);
        Attributes(sb, attributes);
        if (value.Length == 0)
            return sb.Append("/>\n").ToString();
        return sb.Append('>').Append(Encode(value)).Append("</").Append(tag).Append(">\n").ToString();
    }

    private static void Open(StringBuilder sb, string tag, IEnumerable<(string Name, string Value)> attributes)
    {
        sb.Append('<').Append(tag);
        Attributes(sb, attributes);
        sb.Append(">\n");
    }

    private static void Attributes(StringBuilder sb, IEnumerable<(string Name, string Value)> attributes)
    {
        foreach (var (name, value) in attributes)
            sb.Append(' ').Append(name).Append("=\"").Append(Encode(value)).Append('"');
    }

    // MeOS's encodeXML; any other character XML 1.0 does not allow becomes a space.
    private static string Encode(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var ch in text)
        {
            switch (ch)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"': sb.Append("&quot;"); break;
                case '\n': sb.Append("&#10;"); break;
                case '\r': sb.Append("&#13;"); break;
                case '\t': sb.Append(ch); break;
                default: sb.Append(ch < ' ' || ch >= (char)0xFFFE ? ' ' : ch); break;
            }
        }
        return sb.ToString();
    }

    private static string Int(int value) => value.ToString(CultureInfo.InvariantCulture);
}

/// <summary>The kinds of top-level MOP elements.</summary>
public enum MopKind
{
    Competition,
    Control,
    Class,
    Organisation,
    Team,
    Competitor
}

/// <summary>A top-level MOP element: its kind and its id (0 for the competition).</summary>
public readonly record struct MopKey(MopKind Kind, int Id);
