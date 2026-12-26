using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.Iof;

/// <summary>A person id issuer of an IOF file (<c>Person/Id@type</c>, blank = an id without a type) and how many persons
/// carry it.</summary>
public sealed record IofIdTypeCount(string Type, int Count);

/// <summary>
/// Which <c>Person/Id</c> of an IOF file becomes «Код ФСОУ», the code the import matches a runner by. A person's only id is
/// always taken, whatever its type. Of several (<c>&lt;Id type="FSOU"&gt;</c>, <c>&lt;Id type="IOF"&gt;</c>, Eventor…) the import
/// window asks for the issuer; until one is chosen it is the FSOU id, else none (the runner is matched by name).
/// </summary>
public static class IofPersonIds
{
    /// <summary>The issuer taken of several ids when none is chosen.</summary>
    public const string Fsou = "FSOU";

    /// <summary>Whether the file leaves a choice: some person has ids of different issuers.</summary>
    public static bool NeedsChoice(UofParticipantData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.Participants.Any(p => p.PersonIds.Select(i => i.Type).Distinct(StringComparer.OrdinalIgnoreCase).Count() > 1);
    }

    /// <summary>The id issuers of the file with the number of persons carrying each (FSOU first, then the most
    /// common); empty when no person has an id.</summary>
    public static IReadOnlyList<IofIdTypeCount> Types(UofParticipantData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data.Participants
            .SelectMany(p => p.PersonIds.Select(i => i.Type).Distinct(StringComparer.OrdinalIgnoreCase))
            .GroupBy(type => type, StringComparer.OrdinalIgnoreCase)
            .Select(g => new IofIdTypeCount(g.Key, g.Count()))
            .OrderByDescending(t => string.Equals(t.Type, Fsou, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(t => t.Count)
            .ThenBy(t => t.Type, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The issuer offered first: FSOU when the file has it, else the most common one; null for none.</summary>
    public static string? DefaultType(IReadOnlyList<IofIdTypeCount> types) => types.Count == 0 ? null : types[0].Type;

    /// <summary>The rows with «Код ФСОУ» = the id of the issuer <paramref name="type"/> (blank = the id without a type); a
    /// person's only id is kept whatever its type.</summary>
    public static UofParticipantData MatchBy(UofParticipantData data, string type)
    {
        ArgumentNullException.ThrowIfNull(data);
        return data with
        {
            Participants = data.Participants.Select(p => p with { FsouCode = Pick(p.PersonIds, type) }).ToList()
        };
    }

    /// <summary>The value of the id of the issuer <paramref name="type"/>, else of the only id; blank when there are several
    /// and none is of that issuer.</summary>
    internal static string Pick(IReadOnlyList<IofPersonId> ids, string type) =>
        (ids.FirstOrDefault(i => string.Equals(i.Type, type.Trim(), StringComparison.OrdinalIgnoreCase))
         ?? (ids.Count == 1 ? ids[0] : null))?.Value ?? string.Empty;
}
