using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.Iof;

/// <summary>A person id issuer of an IOF EntryList / StartList (<c>Person/Id@type</c>) and how many persons carry it.</summary>
public sealed record IofIdTypeCount(string Type, int Count);

/// <summary>
/// «Зіставляти учасників за»: an IOF entry file may give a person several ids (<c>&lt;Id type="FSOU"&gt;</c>,
/// <c>&lt;Id type="IOF"&gt;</c>, Eventor…). The import matches a runner by «Код ФСОУ», which the reader fills from the FSOU
/// id; another issuer chosen in the import window replaces it with that id (a blank where a person has none, so they
/// match by name). The parser keeps every typed id in <see cref="UofParticipant.Raw"/> as «Id:&lt;type&gt;».
/// </summary>
public static class IofPersonIds
{
    /// <summary>The issuer the reader matches by when the file has it.</summary>
    public const string Fsou = "FSOU";

    private const string Prefix = "Id:";

    /// <summary>The id issuers of the file with the number of persons carrying each (FSOU first, then the most
    /// common); empty when no person has a typed id.</summary>
    public static IReadOnlyList<IofIdTypeCount> Types(UofParticipantData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var participant in data.Participants)
            foreach (var (key, value) in participant.Raw)
                if (key.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && key.Length > Prefix.Length
                    && value.Trim().Length > 0)
                {
                    var type = key[Prefix.Length..].Trim();
                    counts[type] = counts.GetValueOrDefault(type) + 1;
                }
        return counts
            .Select(kv => new IofIdTypeCount(kv.Key, kv.Value))
            .OrderByDescending(t => string.Equals(t.Type, Fsou, StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(t => t.Count)
            .ThenBy(t => t.Type, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>The issuer offered first: FSOU when the file has it, else the most common one; null for none.</summary>
    public static string? DefaultType(IReadOnlyList<IofIdTypeCount> types) => types.Count == 0 ? null : types[0].Type;

    /// <summary>
    /// The rows matched by the <paramref name="type"/> ids: each runner's «Код ФСОУ» becomes that id (blank when the
    /// person has none). FSOU leaves the rows as read (an untyped only id still counts there).
    /// </summary>
    public static UofParticipantData MatchBy(UofParticipantData data, string type)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (string.IsNullOrWhiteSpace(type) || string.Equals(type.Trim(), Fsou, StringComparison.OrdinalIgnoreCase))
            return data;
        var key = Prefix + type.Trim();
        return data with
        {
            Participants = data.Participants
                .Select(p => p with { FsouCode = p.Raw.TryGetValue(key, out var id) ? id.Trim() : string.Empty })
                .ToList()
        };
    }
}
