using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// Reads the two IOF 3.0 lists a competition's set-up imports besides entries and courses (MeOS reads both):
/// <c>ClassList</c> → groups («Групи → Імпорт з XML»; a relay class's legs → «Етапів») and <c>OrganisationList</c> →
/// clubs and regions («Імпорт з IOF XML» on «Регіони» / «Клуби»). Namespace-agnostic, like the other IOF readers; a
/// malformed file reads as nothing.
/// </summary>
public static class IofListReader
{
    /// <summary>The local name of the file's root element («ClassList», «CourseData»…); null when it is not XML.</summary>
    public static string? RootName(string xml)
    {
        if (string.IsNullOrWhiteSpace(xml))
            return null;
        try
        {
            using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings { DtdProcessing = DtdProcessing.Ignore });
            return reader.MoveToContent() == XmlNodeType.Element ? reader.LocalName : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    /// <summary>The classes of a <c>ClassList</c> (blank names skipped, the first of a repeated name kept); null when the
    /// file is not a ClassList.</summary>
    public static IReadOnlyList<IofClassEntry>? ReadClassList(string xml)
    {
        if (Root(xml, "ClassList") is not { } root)
            return null;
        var seen = new HashSet<string>(TextKey.Comparer);
        var classes = new List<IofClassEntry>();
        foreach (var cls in root.Elements().Where(e => e.Name.LocalName == "Class"))
        {
            var name = Value(cls, "Name");
            if (name.Length == 0 || !seen.Add(name))
                continue;
            classes.Add(new IofClassEntry(name, Age(cls, "minAge"), Age(cls, "maxAge"), Legs(cls)));
        }
        return classes;
    }

    /// <summary>The organisations of an <c>OrganisationList</c> (blank names skipped, the first of a repeated name and kind
    /// kept); null when the file is not an OrganisationList.</summary>
    public static IReadOnlyList<IofOrganisationEntry>? ReadOrganisationList(string xml)
    {
        if (Root(xml, "OrganisationList") is not { } root)
            return null;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var organisations = new List<IofOrganisationEntry>();
        foreach (var organisation in root.Elements().Where(e => e.Name.LocalName == "Organisation"))
        {
            var name = Value(organisation, "Name");
            if (name.Length == 0)
                continue;
            var region = string.Equals(
                organisation.Attributes().FirstOrDefault(a => a.Name.LocalName == "type")?.Value.Trim(),
                "NationalRegion", StringComparison.OrdinalIgnoreCase);
            if (seen.Add((region ? "r|" : "c|") + TextKey.Of(name)))
                organisations.Add(new IofOrganisationEntry(name, region));
        }
        return organisations;
    }

    private static XElement? Root(string xml, string name)
    {
        if (RootName(xml) != name)
            return null;
        try
        {
            return XDocument.Parse(xml).Root;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    private static string Value(XElement element, string child) =>
        element.Elements().FirstOrDefault(e => e.Name.LocalName == child)?.Value.Trim() ?? string.Empty;

    // A relay class's legs: its <Leg> elements, else maxNumberOfTeamMembers when above 1 (MeOS reads the same two).
    private static int? Legs(XElement cls)
    {
        var legs = cls.Elements().Count(e => e.Name.LocalName == "Leg");
        if (legs > 0)
            return legs;
        return Age(cls, "maxNumberOfTeamMembers") is > 1 and var members ? members : null;
    }

    private static int? Age(XElement element, string attribute) =>
        int.TryParse(element.Attributes().FirstOrDefault(a => a.Name.LocalName == attribute)?.Value.Trim(),
            NumberStyles.None, CultureInfo.InvariantCulture, out var age) && age > 0
            ? age
            : null;
}
