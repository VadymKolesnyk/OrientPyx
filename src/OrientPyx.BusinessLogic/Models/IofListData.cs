namespace OrientPyx.BusinessLogic.Models;

/// <summary>One <c>&lt;Class&gt;</c> of an IOF 3.0 <c>ClassList</c>: its name, the ages it admits (<c>@minAge</c> /
/// <c>@maxAge</c>; null = no bound) and, for a relay class, its legs (its <c>&lt;Leg&gt;</c> elements, else
/// <c>@maxNumberOfTeamMembers</c> above 1; null = not a relay class).</summary>
public sealed record IofClassEntry(string Name, int? MinAge, int? MaxAge, int? LegCount = null);

/// <summary>One <c>&lt;Organisation&gt;</c> of an IOF 3.0 <c>OrganisationList</c>: its name, and whether it is a region
/// (<c>@type="NationalRegion"</c> — any other type is a club).</summary>
public sealed record IofOrganisationEntry(string Name, bool IsRegion);

/// <summary>
/// What an IOF <c>ClassList</c> import does (or did) to the day's groups: groups added to the day (created, or already in
/// the competition and now joining the day), groups whose empty age window — or, for a relay group, empty number of
/// legs — the file fills, and the rest.
/// </summary>
public sealed record IofClassListImport(int Added, int Updated, int Unchanged);

/// <summary>What an IOF <c>OrganisationList</c> import adds: new clubs, new regions, and the names already there.</summary>
public sealed record IofOrganisationImport(int ClubsAdded, int RegionsAdded, int Existing);

/// <summary>
/// What an IOF file's <c>&lt;Event&gt;</c> header fills (or would fill) of the competition's empty data: its name, start and
/// end date (null = left as it is) and the dates of days by number.
/// </summary>
public sealed record IofEventFill(string? Name, DateOnly? StartDate, DateOnly? EndDate, IReadOnlyList<IofDayDate> DayDates)
{
    /// <summary>Nothing to fill.</summary>
    public bool IsEmpty => Name is null && StartDate is null && EndDate is null && DayDates.Count == 0;
}

/// <summary>A day's date from an IOF file (the race numbered like the day).</summary>
public sealed record IofDayDate(int DayNumber, DateOnly Date);
