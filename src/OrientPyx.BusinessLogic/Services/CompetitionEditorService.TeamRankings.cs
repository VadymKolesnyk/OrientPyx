using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.Results;

namespace OrientPyx.BusinessLogic.Services;

// «Змагання → Рогейн → Заліки»: the team rankings of the current day.
public sealed partial class CompetitionEditorService
{
    public async Task<TeamRankingsData> GetTeamRankingsAsync(CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null || CurrentDay is null)
            return TeamRankingsData.Empty;
        return await ReadTeamRankingsAsync(CurrentDay, cancellationToken);
    }

    private async Task<TeamRankingsData> ReadTeamRankingsAsync(EventDay day, CancellationToken cancellationToken)
    {
        var snapshot = await ReadJudgedSnapshotAsync(FolderPath, day.Id, cancellationToken);
        var rankings = TeamRankingRules.Resolve(snapshot, day.DefaultDiscipline, _strategies);
        var teams = snapshot.Teams.GroupBy(t => t.GroupId).ToDictionary(g => g.Key, g => g.Count());
        var groups = rankings
            .Where(r => !r.IsAdditional)
            .Select(r => new TeamRankingGroupRow(r.Key.Id, r.Name, teams.GetValueOrDefault(r.Key.Id)))
            .ToList();
        return new TeamRankingsData(groups, rankings, TeamRankingRules.PointsRankings(snapshot, rankings));
    }

    // The day's tables with the teams ranked together («Заліки»); the data unchanged on a day without them.
    private ResultProtocolData WithRankingSections(ResultProtocolData data, EventDaySnapshot snapshot, EventDay day)
    {
        if (snapshot.TeamRankingGroups.Count == 0)
            return data;
        var combined = TeamRankingRules.Resolve(snapshot, day.DefaultDiscipline, _strategies).Where(r => r.IsCombined).ToList();
        if (combined.Count == 0)
            return data;

        var byGroup = data.Groups.GroupBy(g => g.GroupId).ToDictionary(g => g.Key, g => g.First());
        var sections = data.Groups
            .Select(g => combined.FirstOrDefault(r => r.Key.GroupId == g.GroupId) is { } ranking ? Section(ranking, g) : g)
            .ToList();
        var order = data.Groups.Select(g => g.Order).DefaultIfEmpty(0).Max();
        foreach (var ranking in combined.Where(r => r.IsAdditional))
            if (byGroup.TryGetValue(ranking.GroupIds[0], out var first))
                sections.Add(Section(ranking, first with
                {
                    Name = ranking.Name, Order = ++order, GroupId = ranking.Key.Id, RankCalculation = null
                }));
        return data with
        {
            Sections = sections,
            ExtraColumns = [.. data.ExtraColumns, ExtraResultColumn.RankingGroup, ExtraResultColumn.RankingPlaces]
        };

        ResultProtocolGroup Section(TeamRankingInfo ranking, ResultProtocolGroup like) => like with
        {
            IsCombined = true,
            Rows = ranking.GroupIds.Where(byGroup.ContainsKey).Select(id => byGroup[id])
                .SelectMany(g => g.Rows.Select(row => (Group: g, Row: row)))
                // A runner without a team is ranked nowhere: their own group's table lists them.
                .Where(x => x.Group.GroupId == ranking.Key.GroupId || x.Row.TeamId is not null)
                .Select(x => x.Row with
                {
                    OwnGroup = x.Group.Name,
                    Result = x.Group.GroupId == ranking.Key.GroupId ? x.Row.Result : ResultIn(ranking, x.Row.Result)
                })
                .ToList()
        };

        // The result as this ranking has it: its place, the rank earned here, «Очки» only when they are by this place.
        static ParticipantDayResult ResultIn(TeamRankingInfo ranking, ParticipantDayResult result)
        {
            var place = result.ExtraPlaces.FirstOrDefault(p => p.Key == ranking.Key);
            return result with
            {
                Place = place?.Place,
                AwardedRank = place?.AwardedRank,
                Points = place is { ScoresPoints: true } ? result.Points : null
            };
        }
    }

    public async Task ChangeTeamRankingsAsync(TeamRankingChanges changes, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(changes);
        if (CurrentEvent is null || CurrentDay is null || changes.IsEmpty)
            return;
        var dayId = CurrentDayId;
        await EnsureDayEditableAsync(dayId, cancellationToken);
        await _eventStore.ChangeTeamRankingsAsync(FolderPath, dayId, changes, cancellationToken);
    }

    public async Task<TeamRankingNameResult> SaveTeamRankingNameAsync(
        Guid rankingId, string name, CancellationToken cancellationToken = default)
    {
        name = (name ?? string.Empty).Trim();
        if (name.Length == 0)
            return TeamRankingNameResult.Blank;
        if (CurrentEvent is null || CurrentDay is null)
            return TeamRankingNameResult.Saved;

        // Every ranking of the day prints under its name, a group's own under the group's.
        var data = await ReadTeamRankingsAsync(CurrentDay, cancellationToken);
        if (data.Rankings.Any(r => r.Key.RankingId != rankingId && TextKey.Same(r.Name, name)))
            return TeamRankingNameResult.Taken;
        var additional = data.Rankings.Where(r => r.IsAdditional).ToList();
        var index = additional.FindIndex(r => r.Key.RankingId == rankingId);
        await ChangeTeamRankingsAsync(new TeamRankingChanges
        {
            Save = [new TeamRanking { Id = rankingId, Name = name, Order = (index < 0 ? additional.Count : index) + 1 }]
        }, cancellationToken);
        return TeamRankingNameResult.Saved;
    }

    public async Task MoveTeamRankingAsync(Guid rankingId, int offset, CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null || CurrentDay is null)
            return;
        var additional = (await ReadTeamRankingsAsync(CurrentDay, cancellationToken)).Rankings.Where(r => r.IsAdditional).ToList();
        var from = additional.FindIndex(r => r.Key.RankingId == rankingId);
        var to = from + offset;
        if (from < 0 || to < 0 || to >= additional.Count)
            return;
        var moved = additional[from];
        additional.RemoveAt(from);
        additional.Insert(to, moved);
        await ChangeTeamRankingsAsync(new TeamRankingChanges
        {
            Save = additional.Select((r, i) => new TeamRanking { Id = r.Key.Id, Name = r.Name, Order = i + 1 }).ToList()
        }, cancellationToken);
    }

    public async Task<TeamRankingChanges> CopyTeamRankingsFromDayAsync(Guid sourceDayId, CancellationToken cancellationToken = default)
    {
        if (CurrentEvent is null || CurrentDay is null)
            return new TeamRankingChanges();
        var days = await _eventStore.GetDaysAsync(FolderPath, cancellationToken);
        if (days.FirstOrDefault(d => d.Id == sourceDayId) is not { } sourceDay)
            return new TeamRankingChanges();
        var source = await ReadTeamRankingsAsync(sourceDay, cancellationToken);
        var current = await ReadTeamRankingsAsync(CurrentDay, cancellationToken);

        // The current day ends up with the source day's rankings, for the groups it runs. An additional ranking of the
        // same name is kept (and refilled), the others are replaced.
        var here = current.Groups.Select(g => g.GroupId).ToHashSet();
        var ids = new Dictionary<TeamRankingKey, TeamRankingKey>();
        var save = new List<TeamRanking>();
        foreach (var ranking in source.Rankings.Where(r => r.IsAdditional))
        {
            // The name of a group of this day is taken.
            if (current.Rankings.Any(r => !r.IsAdditional && TextKey.Same(r.Name, ranking.Name)))
                continue;
            var id = current.Rankings.FirstOrDefault(r => r.IsAdditional && TextKey.Same(r.Name, ranking.Name))?.Key.Id ?? Guid.NewGuid();
            ids[ranking.Key] = TeamRankingKey.Additional(id);
            save.Add(new TeamRanking { Id = id, Name = ranking.Name, Order = save.Count + 1 });
        }
        TeamRankingKey? Here(TeamRankingKey key) =>
            key.GroupId is { } g ? here.Contains(g) ? key : null : ids.TryGetValue(key, out var mapped) ? mapped : null;

        static IEnumerable<TeamRankingLink> LinksOf(TeamRankingsData data) => data.Rankings.SelectMany(r =>
            r.GroupIds.Concat(r.Rejected.Keys).Where(g => r.Key.GroupId != g).Select(g => new TeamRankingLink(r.Key, g)));
        var wanted = LinksOf(source)
            .Where(l => here.Contains(l.GroupId) && Here(l.Ranking) is not null)
            .Select(l => l with { Ranking = Here(l.Ranking)!.Value })
            .ToHashSet();
        var existing = LinksOf(current).ToHashSet();
        return new TeamRankingChanges
        {
            Save = save,
            Delete = current.Rankings.Where(r => r.IsAdditional && save.All(s => s.Id != r.Key.Id)).Select(r => r.Key.Id).ToList(),
            Add = wanted.Except(existing).ToList(),
            Remove = existing.Except(wanted).ToList(),
            Points = here.Select(g => new TeamRankingLink(
                source.PointsRanking.TryGetValue(g, out var key) && Here(key) is { } mapped ? mapped : TeamRankingKey.OfGroup(g), g)).ToList()
        };
    }
}
