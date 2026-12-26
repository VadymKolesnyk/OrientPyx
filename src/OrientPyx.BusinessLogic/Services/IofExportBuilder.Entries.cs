using System.Globalization;
using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Iof;

namespace OrientPyx.BusinessLogic.Services;

// The EntryList. Days of one person that say the same (class, chip) are one PersonEntry with their RaceNumbers; days that
// differ are entries of their own, since the standard has no class or chip per race. A relay team or a rogaine patrol is a
// TeamEntry per day.
public sealed partial class IofExportBuilder
{
    public IofEntryList BuildEntryList(IofExportData data, IofExportOptions options)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(options);

        var multi = data.Days.Count > 1;
        var teams = new List<IofTeamEntry>();
        var persons = new List<EntryDays>();
        var byKey = new Dictionary<(Guid Person, string Class, string Chip, int FeeDay), EntryDays>();
        // A payment for the whole competition is written once, on the person's first entry.
        var paid = new HashSet<Guid>();

        IofAssignedFee? Fee(IofEntryRow row)
        {
            if ((row.Paid is null && !row.RaisedFee) || (!row.PaymentPerDay && !paid.Add(row.ParticipantId)))
                return null;
            return new IofAssignedFee(options.FeeLabel, row.RaisedFee, row.Paid);
        }

        foreach (var day in data.Days)
        {
            var race = multi ? day.Race.DayNumber : (int?)null;
            var rows = day.Entries
                .Where(e => Included(options, e.GroupName))
                .OrderBy(e => e.GroupName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(e => e.FullName, StringComparer.CurrentCultureIgnoreCase)
                .ToList();

            bool InTeam(IofEntryRow row) =>
                row.Team is not null && ClassInfo(day, row.GroupName).Competitors != CompetitorModel.Individual;

            foreach (var team in rows.Where(InTeam).GroupBy(e => e.Team!.Id)
                         .OrderBy(g => g.First().GroupName, StringComparer.CurrentCultureIgnoreCase)
                         .ThenBy(g => TeamNumbers.SortKey(g.First().Team!.Number))
                         .ThenBy(g => g.First().Team!.Name, StringComparer.CurrentCultureIgnoreCase))
            {
                var first = team.First();
                var patrol = ClassInfo(day, first.GroupName).Competitors == CompetitorModel.Team;
                var members = team
                    .OrderBy(e => patrol ? 0 : e.Leg ?? int.MaxValue)
                    .Select((e, i) => new IofTeamEntryPerson(
                        Person(e.FullName, e.BirthDate, e.ClubName, e.RegionName, day.Runners.GetValueOrDefault(e.ParticipantId), options),
                        Organisation(e.ClubName, e.RegionName, options),
                        patrol ? 1 : e.Leg,
                        patrol ? i + 1 : null,
                        ChipOf(e.Chip),
                        Fee(e)))
                    .ToList();
                teams.Add(new IofTeamEntry(
                    first.Team!.Name, Organisation(first.Team.ClubName, first.Team.RegionName, options), members,
                    Blank(first.GroupName), race));
            }

            foreach (var row in rows.Where(e => !InTeam(e)))
            {
                // A fee paid per day belongs to its day alone.
                var feeDay = row.PaymentPerDay && (row.Paid is not null || row.RaisedFee) ? day.Race.DayNumber : 0;
                var key = (row.ParticipantId, TextKey.Of(row.GroupName), ChipOf(row.Chip) ?? string.Empty, feeDay);
                if (!byKey.TryGetValue(key, out var entry))
                {
                    byKey[key] = entry = new EntryDays(new IofPersonEntry(
                        Person(row.FullName, row.BirthDate, row.ClubName, row.RegionName,
                            day.Runners.GetValueOrDefault(row.ParticipantId), options),
                        Organisation(row.ClubName, row.RegionName, options),
                        ChipOf(row.Chip), Blank(row.GroupName), [], Fee(row), IofClock.Truncate(row.CreatedAt)));
                    persons.Add(entry);
                }
                if (race is { } number)
                    entry.Days.Add(number);
            }
        }

        return new IofEntryList(
            Header(options), Event(data, options), teams,
            persons.Select(p => p.Entry with { RaceNumbers = p.Days }).ToList());
    }

    private sealed record EntryDays(IofPersonEntry Entry)
    {
        public List<int> Days { get; } = [];
    }
}
