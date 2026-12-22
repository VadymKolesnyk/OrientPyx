using Microsoft.EntityFrameworkCore;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.DataAccess.Persistence;

// «Заліки»: the day's additional team rankings and the groups counted in each.
public sealed partial class EventStore
{
    public async Task ChangeTeamRankingsAsync(
        string eventFolderPath, Guid dayId, TeamRankingChanges changes, CancellationToken cancellationToken = default)
    {
        if (changes.IsEmpty)
            return;

        await using var db = EventDbContextFactory.Create(eventFolderPath);
        var rankings = await db.TeamRankings.Where(r => r.EventDayId == dayId).ToListAsync(cancellationToken);
        var rows = await db.TeamRankingGroups.Where(r => r.EventDayId == dayId).ToListAsync(cancellationToken);

        foreach (var ranking in rankings.Where(r => changes.Delete.Contains(r.Id)).ToList())
        {
            db.TeamRankings.Remove(ranking);
            rankings.Remove(ranking);
            foreach (var row in rows.Where(r => r.RankingId == ranking.Id).ToList())
                Drop(row);
        }
        foreach (var saved in changes.Save)
        {
            if (rankings.FirstOrDefault(r => r.Id == saved.Id) is { } existing)
            {
                existing.Name = saved.Name;
                existing.Order = saved.Order;
                continue;
            }
            var added = new TeamRanking { Id = saved.Id, EventDayId = dayId, Name = saved.Name, Order = saved.Order };
            db.TeamRankings.Add(added);
            rankings.Add(added);
        }

        foreach (var link in changes.Remove)
            foreach (var row in Find(link))
                Drop(row);
        foreach (var link in changes.Add)
        {
            // An additional ranking deleted meanwhile on another computer takes no groups.
            if (link.Ranking.GroupId == link.GroupId || Find(link).Count > 0
                || (link.Ranking.RankingId is { } id && rankings.All(r => r.Id != id)))
                continue;
            var row = new TeamRankingGroup
            {
                EventDayId = dayId, RankingId = link.Ranking.RankingId, TargetGroupId = link.Ranking.GroupId, GroupId = link.GroupId
            };
            db.TeamRankingGroups.Add(row);
            rows.Add(row);
        }
        foreach (var choice in changes.Points)
        {
            var chosen = Find(choice).FirstOrDefault();
            if (chosen is null && choice.Ranking.GroupId != choice.GroupId)
                continue;
            foreach (var row in rows.Where(r => r.GroupId == choice.GroupId))
                row.ScoresPoints = row == chosen;
        }
        await db.SaveChangesAsync(cancellationToken);

        List<TeamRankingGroup> Find(TeamRankingLink link) =>
            rows.Where(r => r.GroupId == link.GroupId && TeamRankingKey.Of(r) == link.Ranking).ToList();

        void Drop(TeamRankingGroup row)
        {
            db.TeamRankingGroups.Remove(row);
            rows.Remove(row);
        }
    }

    // A group leaving a day (or the competition: dayId null) leaves its rankings: its teams no longer count in others',
    // and no one's in its own.
    private static async Task RemoveFromTeamRankingsAsync(
        EventDbContext db, Guid groupId, Guid? dayId, CancellationToken cancellationToken) =>
        db.TeamRankingGroups.RemoveRange(await db.TeamRankingGroups
            .Where(r => (r.GroupId == groupId || r.TargetGroupId == groupId) && (dayId == null || r.EventDayId == dayId))
            .ToListAsync(cancellationToken));

    // A merged group's part in the rankings passes to the group it was merged into, except what that one already has or
    // what would add it to its own ranking.
    private static async Task MergeTeamRankingsAsync(
        EventDbContext db, Guid sourceGroupId, Guid targetGroupId, CancellationToken cancellationToken)
    {
        var rows = await db.TeamRankingGroups.ToListAsync(cancellationToken);
        Guid Merged(Guid id) => id == sourceGroupId ? targetGroupId : id;
        bool Touched(TeamRankingGroup r) => r.GroupId == sourceGroupId || r.TargetGroupId == sourceGroupId;
        var kept = rows.Where(r => !Touched(r)).Select(r => (r.EventDayId, r.RankingId, r.TargetGroupId, r.GroupId)).ToHashSet();
        var scored = rows.Where(r => r.ScoresPoints && r.GroupId == targetGroupId).Select(r => r.EventDayId).ToHashSet();
        foreach (var row in rows.Where(Touched))
        {
            var group = Merged(row.GroupId);
            Guid? own = row.TargetGroupId is { } t ? Merged(t) : null;
            if (own == group || !kept.Add((row.EventDayId, row.RankingId, own, group)))
            {
                db.TeamRankingGroups.Remove(row);
                continue;
            }
            // The points choice of the group that stays wins.
            if (row.GroupId == sourceGroupId && row.ScoresPoints && !scored.Add(row.EventDayId))
                row.ScoresPoints = false;
            row.GroupId = group;
            row.TargetGroupId = own;
        }
    }
}
