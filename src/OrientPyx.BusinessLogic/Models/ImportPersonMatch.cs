using OrientPyx.BusinessLogic.Entities;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// The all-days import's second way to recognise an athlete already in the competition: a row the ФСОУ code did not find is
/// the person of the same name and birth year, when the row or that person has no code (two different codes are two people).
/// Each person is taken by one row. The store's import and its preview both call it, so what is shown is what is done.
/// </summary>
public static class ImportPersonMatch
{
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

        var taken = rows.Select(OfCode).OfType<Participant>().Select(p => p.Id).ToHashSet();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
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
