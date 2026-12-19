namespace OrientPyx.BusinessLogic.Services;

/// <summary>The page whose «Імпорт» reads an XML file of a given kind.</summary>
public enum XmlImportPage
{
    /// <summary>Not a file the program knows (not XML, or another root element).</summary>
    Unknown,

    /// <summary>«Учасники → Імпорт з файлу»: UOF, IOF <c>EntryList</c> / <c>StartList</c> / <c>ResultList</c>.</summary>
    Participants,

    /// <summary>«Групи» / «КП» → «Імпорт з XML»: IOF <c>CourseData</c> (2.0.3 or 3.0).</summary>
    Courses,

    /// <summary>«Групи → Імпорт з XML»: IOF <c>ClassList</c>.</summary>
    Classes,

    /// <summary>«Регіони» / «Клуби» → «Імпорт з IOF XML»: IOF <c>OrganisationList</c>.</summary>
    Organisations,

    /// <summary>An IOF list the program does not import (<c>CompetitorList</c>, <c>ServiceRequestList</c>,
    /// <c>ControlCardList</c>, <c>EventList</c>).</summary>
    Unsupported
}

/// <summary>
/// Which page imports an XML file, by its root element — so an import given another page's file names the right page
/// instead of failing with a format error.
/// </summary>
public static class XmlImportPages
{
    /// <summary>The page for a file whose root element is <paramref name="rootName"/> (<see cref="IofListReader.RootName"/>).</summary>
    public static XmlImportPage Of(string? rootName) => rootName switch
    {
        "UOFData" or "EntryList" or "StartList" or "ResultList" => XmlImportPage.Participants,
        "CourseData" => XmlImportPage.Courses,
        "ClassList" => XmlImportPage.Classes,
        "OrganisationList" => XmlImportPage.Organisations,
        "CompetitorList" or "ServiceRequestList" or "ControlCardList" or "EventList" => XmlImportPage.Unsupported,
        _ => XmlImportPage.Unknown
    };
}
