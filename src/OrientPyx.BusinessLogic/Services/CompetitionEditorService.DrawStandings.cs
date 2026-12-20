using System.Globalization;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

// The inputs of a seeding / a pursuit: the earlier days' results per runner (see DrawRatings).
public sealed partial class CompetitionEditorService
{
    public async Task<DrawStandings> GetDrawStandingsAsync(
        Guid dayId, IReadOnlyList<Guid> earlierDayIds, string? fieldKey, CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null)
            return DrawStandings.Empty;

        var folder = FolderPath;
        var days = await _eventStore.GetDaysAsync(folder, cancellationToken);
        var day = days.FirstOrDefault(d => d.Id == dayId);
        if (day is null)
            return DrawStandings.Empty;

        var earlier = days.Where(d => d.Number < day.Number).ToList();
        var previous = earlier.OrderByDescending(d => d.Number).FirstOrDefault();
        var wanted = (earlierDayIds ?? []).ToHashSet();
        if (previous is not null)
            wanted.Add(previous.Id);

        var byParticipant = new Dictionary<Guid, Dictionary<Guid, DrawDayStanding>>();
        foreach (var d in earlier.Where(d => wanted.Contains(d.Id)))
        {
            var snapshot = await ReadJudgedSnapshotAsync(folder, d.Id, cancellationToken);
            var results = await ComputeDayResultsAsync(folder, d, cancellationToken, snapshot: snapshot);
            foreach (var link in DistinctLinks(snapshot.Links))
            {
                if (link.GroupId is not { } gid || !results.TryGetValue(link.Id, out var r))
                    continue;
                if (!byParticipant.TryGetValue(link.ParticipantId, out var perDay))
                    byParticipant[link.ParticipantId] = perDay = [];
                perDay[d.Id] = new DrawDayStanding(gid, r.Status, r.RankingTime, r.Points, r.Place);
            }
        }

        var fields = new Dictionary<Guid, decimal>();
        if (!string.IsNullOrWhiteSpace(fieldKey))
        {
            var values = await _eventStore.GetParticipantFieldValuesAsync(folder, cancellationToken);
            foreach (var v in values.Where(v => v.Key == fieldKey))
                if (decimal.TryParse(v.Value.Trim().Replace(',', '.'), NumberStyles.Number, CultureInfo.InvariantCulture, out var n))
                    fields[v.ParticipantId] = n;
        }

        return new DrawStandings(
            byParticipant.ToDictionary(kv => kv.Key, kv => (IReadOnlyDictionary<Guid, DrawDayStanding>)kv.Value),
            fields,
            previous?.Id);
    }
}
