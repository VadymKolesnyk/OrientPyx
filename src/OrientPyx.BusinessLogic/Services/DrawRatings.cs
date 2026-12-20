using System.Globalization;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// Ratings and totals of a group's members for a seeding or a pursuit, from <see cref="DrawStandings"/>. Pure.
/// A day counts for a runner only in the SAME group (a runner who ran another group that day missed it).
/// </summary>
public static class DrawRatings
{
    /// <summary>
    /// The total of each member over the chosen days. Time: only members OK on every chosen day (in this group) get one.
    /// Points: every member gets one (a missed day = 0), unless <paramref name="requireAnyDay"/> and the member has no
    /// result on any chosen day.
    /// </summary>
    public static Dictionary<Guid, DrawTotal> Totals(
        DrawGroup group, DrawStandings standings, IReadOnlyCollection<Guid> dayIds, DrawBasis basis, bool requireAnyDay = false)
    {
        var result = new Dictionary<Guid, DrawTotal>();
        foreach (var m in group.Members)
        {
            if (basis == DrawBasis.Time)
            {
                if (dayIds.Count == 0)
                    continue;
                var sum = TimeSpan.Zero;
                var ok = true;
                foreach (var d in dayIds)
                {
                    var s = standings.Get(m.ParticipantId, d, group.GroupId);
                    if (s is not { Status: FinishStatus.Ok, RankingTime: { } t })
                    {
                        ok = false;
                        break;
                    }
                    sum += t;
                }
                if (ok)
                    result[m.LinkId] = new DrawTotal(sum, null);
            }
            else
            {
                var sum = 0m;
                var any = false;
                foreach (var d in dayIds)
                    if (standings.Get(m.ParticipantId, d, group.GroupId) is { } s)
                    {
                        any = true;
                        sum += s.Points ?? 0m;
                    }
                if (any || !requireAnyDay)
                    result[m.LinkId] = new DrawTotal(null, sum);
            }
        }
        return result;
    }

    /// <summary>The rating of every member that has one (keyed by link id); the others are not in the result.</summary>
    public static Dictionary<Guid, DrawRating> For(DrawGroup group, DrawStandings standings, SeedingSettings settings)
    {
        var ratings = new Dictionary<Guid, DrawRating>();
        switch (settings.Source)
        {
            case SeedSource.PreviousDayPlace:
                if (standings.PreviousDayId is { } prev)
                    foreach (var m in group.Members)
                        if (standings.Get(m.ParticipantId, prev, group.GroupId) is { Place: { } p })
                            ratings[m.LinkId] = new DrawRating(p, p.ToString(CultureInfo.InvariantCulture));
                break;

            case SeedSource.DaysPlace:
                var totals = Totals(group, standings, settings.DayIds, settings.Basis, requireAnyDay: true);
                var ordered = totals.OrderBy(t => settings.Basis == DrawBasis.Time
                    ? (double)t.Value.Time!.Value.Ticks
                    : -(double)t.Value.Points!.Value).ToList();
                var place = 0;
                double? last = null;
                for (var i = 0; i < ordered.Count; i++)
                {
                    var key = settings.Basis == DrawBasis.Time
                        ? (double)ordered[i].Value.Time!.Value.Ticks
                        : -(double)ordered[i].Value.Points!.Value;
                    if (last is null || key != last)
                        place = i + 1;
                    last = key;
                    ratings[ordered[i].Key] = new DrawRating(place, place.ToString(CultureInfo.InvariantCulture)
                        + " (" + (settings.Basis == DrawBasis.Time
                            ? ShownTime.Result(ordered[i].Value.Time)
                            : FormatNumber(ordered[i].Value.Points!.Value)) + ")");
                }
                break;

            case SeedSource.PointsSum:
                foreach (var kv in Totals(group, standings, settings.DayIds, DrawBasis.Points, requireAnyDay: true))
                    ratings[kv.Key] = new DrawRating(-(double)kv.Value.Points!.Value, FormatNumber(kv.Value.Points!.Value));
                break;

            case SeedSource.Field:
                foreach (var m in group.Members)
                    if (standings.Fields.TryGetValue(m.ParticipantId, out var v))
                        ratings[m.LinkId] = new DrawRating(
                            settings.HigherIsStronger ? -(double)v : (double)v, FormatNumber(v));
                break;
        }
        return ratings;
    }

    private static string FormatNumber(decimal v) => v.ToString("0.##", CultureInfo.InvariantCulture);
}
