using OrientPyx.BusinessLogic.Entities;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// The all-days import's second way to recognise an athlete already in the competition: a row the ФСОУ code did not find is
/// the person of the same name and birth year, when the row or that person has no code (two different codes are two people).
/// Each person is taken by one row. The store's import and its preview both call it, so what is shown is what is done.
/// </summary>
public static class ImportPersonMatch
{
    /// <summary>
    /// Row index → the first row of the same person, for a file that enters a person several times: another group or chip on
    /// another day (IOF <c>PersonEntry</c> has no class or chip per race). The same person = the same code, or — neither row
    /// having one — the same name with the same birth date (without dates: the same club and region); and the rows name
    /// their days, no day twice. Rows that overlap are left to the preview, which points them out.
    /// </summary>
    public static IReadOnlyDictionary<int, int> RepeatedRows(IReadOnlyList<UofParticipant> rows)
    {
        var result = new Dictionary<int, int>();
        var people = new Dictionary<string, List<(int First, HashSet<int> Days)>>(StringComparer.Ordinal);
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var name = ParticipantNameKey.Of(row.FullName);
            var code = row.FsouCode.Trim();
            if (row.DayNumbers.Count == 0 || (code.Length == 0 && name.Length == 0))
                continue;
            var key = code.Length > 0 ? "code|" + TextKey.Of(code)
                : row.BirthDate is { } born ? $"born|{name}|{born:yyyy-MM-dd}"
                : $"from|{name}|{TextKey.Of(row.Club.Trim())}|{TextKey.Of(row.Region.Trim())}";
            if (!people.TryGetValue(key, out var same))
                people[key] = same = [];
            var index = same.FindIndex(p => !p.Days.Overlaps(row.DayNumbers));
            if (index < 0)
            {
                same.Add((i, row.DayNumbers.ToHashSet()));
                continue;
            }
            same[index].Days.UnionWith(row.DayNumbers);
            result[i] = same[index].First;
        }
        return result;
    }

    /// <summary>
    /// An import into one day of a file that enters a person several times: the rows of theirs for other days, when one is for
    /// that day — they would put the runner into another day's group.
    /// </summary>
    public static IReadOnlyCollection<int> OtherDayRows(IReadOnlyList<UofParticipant> rows, int dayNumber)
    {
        var repeated = RepeatedRows(rows);
        return repeated.GroupBy(r => r.Value, r => r.Key)
            .Select(g => g.Append(g.Key).ToList())
            .Where(own => own.Any(i => rows[i].DayNumbers.Contains(dayNumber)))
            .SelectMany(own => own.Where(i => !rows[i].DayNumbers.Contains(dayNumber)))
            .ToList();
    }

    /// <summary>Row index → the athlete recognised by name and birth year (rows found by code are not here).</summary>
    public static IReadOnlyDictionary<int, Participant> ByNameAndYear(
        IReadOnlyList<UofParticipant> rows, IReadOnlyList<Participant> participants, IReadOnlyDictionary<Guid, string> clubs)
    {
        var result = new Dictionary<int, Participant>();
        if (participants.Count == 0)
            return result;
        var byCode = participants
            .Where(p => !string.IsNullOrWhiteSpace(p.FsouCode))
            .GroupBy(p => p.FsouCode.Trim(), TextKey.Comparer)
            .ToDictionary(g => g.Key, g => g.First(), TextKey.Comparer);
        var byPerson = participants
            .Where(p => p.BirthDate is not null && ParticipantNameKey.Of(p.FullName).Length > 0)
            .ToLookup(p => (ParticipantNameKey.Of(p.FullName), p.BirthDate!.Value.Year));

        Participant? OfCode(UofParticipant row) =>
            row.FsouCode.Trim() is { Length: > 0 } code ? byCode.GetValueOrDefault(code) : null;

        var repeated = RepeatedRows(rows);
        var taken = rows.Select(OfCode).OfType<Participant>().Select(p => p.Id).ToHashSet();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            // Another entry of someone already recognised (their other days).
            if (repeated.TryGetValue(i, out var first) && result.TryGetValue(first, out var same))
            {
                result[i] = same;
                continue;
            }
            if (row.BirthDate is not { } born || OfCode(row) is not null)
                continue;
            var hasCode = row.FsouCode.Trim().Length > 0;
            var free = byPerson[(ParticipantNameKey.Of(row.FullName), born.Year)]
                .Where(p => !taken.Contains(p.Id) && (!hasCode || string.IsNullOrWhiteSpace(p.FsouCode)))
                .ToList();
            var match = free.Count <= 1
                ? free.FirstOrDefault()
                : free.FirstOrDefault(p => p.BirthDate?.Date == born.Date && SameClub(p, row))
                  ?? free.FirstOrDefault(p => p.BirthDate?.Date == born.Date)
                  ?? free.FirstOrDefault(p => SameClub(p, row))
                  ?? free[0];
            if (match is null)
                continue;
            taken.Add(match.Id);
            result[i] = match;
        }
        return result;

        bool SameClub(Participant p, UofParticipant row) =>
            row.Club.Trim().Length > 0 && p.ClubId is { } id && clubs.TryGetValue(id, out var club) && TextKey.Same(club.Trim(), row.Club.Trim());
    }
}
