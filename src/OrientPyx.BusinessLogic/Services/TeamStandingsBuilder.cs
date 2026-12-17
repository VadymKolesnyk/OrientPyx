using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// The overall team standings (загальнокомандний залік, docs/team-standings-plan.md §3.3) — pure, no I/O. Per counted day:
/// a team's best <see cref="TeamStanding.IndividualCount"/> individual results (OK, in competition, with «Очки») plus its
/// best <see cref="TeamStanding.TeamResultCount"/> team results (relays and team rogaines whose members are all of the
/// team) — a team result's points shown split equally between its runners; the total is the sum of the days. Ties are
/// broken by the standing's <see cref="TeamTieBreak"/>, only then shared; a team over <see cref="TeamStanding.MaxMembers"/>
/// not kept in is out of competition (no place, the others close up); a team without a counted point goes last, with no
/// place.
/// </summary>
public sealed partial class TeamStandingsBuilder : ITeamStandingsBuilder
{
    /// <summary>«Очки» are counted with two decimals.</summary>
    private const int PointDecimals = 2;

    public TeamStandingResult Build(TeamStanding standing, TeamStandingsData data)
    {
        ArgumentNullException.ThrowIfNull(standing);
        ArgumentNullException.ThrowIfNull(data);

        var dataByDay = data.Days.ToDictionary(d => d.DayId);
        var columns = standing.Days
            .Where(d => d.Counted && dataByDay.ContainsKey(d.DayId))
            .Select(d => dataByDay[d.DayId])
            .ToList();
        var groupIds = standing.GroupIds.ToHashSet();
        var withTeamResults = standing.TeamResultCount > 0;
        var warnings = new List<TeamStandingWarning>();
        var teams = new Dictionary<TeamKey, TeamTally>();
        var mixed = new List<TeamStandingMixedTeam>();

        TeamKey? KeyOf(Guid participantId) =>
            data.People.TryGetValue(participantId, out var person) ? person.TeamOf(standing) : null;

        TeamTally Tally(TeamKey key)
        {
            if (!teams.TryGetValue(key, out var tally))
                teams[key] = tally = new TeamTally(key, columns.Count);
            return tally;
        }

        for (var column = 0; column < columns.Count; column++)
        {
            var day = columns[column];
            var sections = day.Sections.Where(s => groupIds.Contains(s.GroupId)).ToList();

            // Individual results: every member's cell; the team's best ones count.
            var candidates = new Dictionary<TeamKey, List<(Guid Participant, TeamStandingCell Cell)>>();
            foreach (var section in sections.Where(s => s.Competitors == CompetitorModel.Individual))
            {
                if (!section.HasPointsRule && section.Individuals.Count > 0)
                    warnings.Add(new TeamStandingWarning(TeamStandingWarningKind.GroupWithoutRule, section.GroupName, day.Number));
                foreach (var entry in section.Individuals)
                {
                    if (KeyOf(entry.ParticipantId) is not { } key)
                        continue;
                    var points = Round(entry.Points);
                    var cell = new TeamStandingCell(section.GroupName, entry.Place, entry.Status, points, entry.OutOfCompetition, Counted: false);
                    Tally(key).Member(entry.ParticipantId).Days[column] = cell;
                    if (entry.Status == FinishStatus.Ok && !entry.OutOfCompetition && points > 0)
                    {
                        if (!candidates.TryGetValue(key, out var list))
                            candidates[key] = list = [];
                        list.Add((entry.ParticipantId, cell));
                    }
                }
            }
            foreach (var (key, list) in candidates)
            {
                var tally = teams[key];
                foreach (var (participant, cell) in list
                             .OrderByDescending(c => c.Cell.Points)
                             .ThenBy(c => c.Cell.Place ?? int.MaxValue)
                             .Take(Math.Max(0, standing.IndividualCount)))
                {
                    var counted = cell with { Counted = true };
                    tally.Member(participant).Days[column] = counted;
                    tally.DayTotals[column] += counted.Points ?? 0;
                    tally.CountIndividualPlace(column, counted.Place);
                }
            }

            // Team results (relays, team rogaines). Everyone of such a team is of their own team's people (its size) and
            // shows the team's group and place that day, whether or not the result counts — a member of a «збірна» too.
            // A team of members all of one scoring team scores for it (when the standing counts team results); any other
            // is «збірна», giving nothing.
            var teamCandidates = new Dictionary<TeamKey, List<(TeamStandingTeamResult Result, IReadOnlyList<Guid> Runners)>>();
            foreach (var section in sections.Where(s => s.Competitors is CompetitorModel.TeamWithLegs or CompetitorModel.Team))
            {
                if (withTeamResults && !section.HasPointsRule && section.Teams.Count > 0)
                    warnings.Add(new TeamStandingWarning(TeamStandingWarningKind.GroupWithoutRule, section.GroupName, day.Number));
                foreach (var team in section.Teams)
                {
                    var keys = team.Members.Select(KeyOf).ToList();
                    var shown = new TeamStandingCell(section.GroupName, team.Place, team.Status, null, team.OutOfCompetition,
                        Counted: false, TeamShare: true);
                    for (var m = 0; m < team.Members.Count; m++)
                        if (keys[m] is { } own)
                            Tally(own).Member(team.Members[m]).Days[column] ??= shown; // an individual result that day stays

                    var points = Round(team.Points);
                    var scores = withTeamResults && team.Status == FinishStatus.Ok && !team.OutOfCompetition && points > 0;
                    if (!scores)
                        continue;
                    if (keys.Count > 0 && keys.All(k => k is not null) && keys.Distinct().Count() == 1)
                    {
                        var key = keys[0]!.Value;
                        if (!teamCandidates.TryGetValue(key, out var list))
                            teamCandidates[key] = list = [];
                        list.Add((new TeamStandingTeamResult(day.DayId, section.Competitors, section.GroupName, team.Name, team.Number,
                            team.Place, points!.Value, Counted: false), team.Members));
                    }
                    else
                    {
                        mixed.Add(new TeamStandingMixedTeam(day.DayId, section.Competitors, section.GroupName, team.Name, team.Number,
                            team.Place, points, keys.Select(k => k?.Label ?? "—").Distinct(StringComparer.Ordinal).ToList()));
                    }
                }
            }
            foreach (var (key, list) in teamCandidates)
            {
                var tally = teams[key];
                var ordered = list.OrderByDescending(r => r.Result.Points).ThenBy(r => r.Result.Place ?? int.MaxValue).ToList();
                for (var i = 0; i < ordered.Count; i++)
                {
                    var (teamResult, runners) = ordered[i];
                    var counted = i < standing.TeamResultCount;
                    tally.TeamResults.Add(teamResult with { Counted = counted });

                    // The points shown split equally between the runners (to the cent, so the shares add up to them). A
                    // runner's cell shows the result that counts: a counted share takes the place of an individual result
                    // of that day that does not count (a runner should not run both; the data may say so).
                    var shares = Shares(teamResult.Points, runners.Count);
                    for (var r = 0; r < runners.Count; r++)
                    {
                        var member = tally.Member(runners[r]);
                        if (member.Days[column] is { TeamShare: true } || (counted && member.Days[column] is { Counted: false }))
                            member.Days[column] = new TeamStandingCell(teamResult.Group, teamResult.Place, FinishStatus.Ok, shares[r],
                                OutOfCompetition: false, counted, TeamShare: true);
                    }

                    if (!counted)
                        continue;
                    tally.DayTotals[column] += teamResult.Points;
                    tally.CountTeamPlace(column, teamResult.Place);
                }
            }
        }

        // A team over the limit is out of competition, unless the page keeps it in.
        var outOfCompetition = new HashSet<TeamKey>();
        if (standing.MaxMembers is { } max)
            foreach (var tally in teams.Values.Where(t => t.Members.Count > max).OrderBy(t => t.Key.Label, StringComparer.CurrentCulture))
            {
                warnings.Add(new TeamStandingWarning(TeamStandingWarningKind.TooManyMembers, tally.Key.Label,
                    Count: tally.Members.Count, TeamId: tally.Key.Id));
                if (!standing.OversizedInCompetition.Contains(tally.Key.Id))
                    outOfCompetition.Add(tally.Key);
            }

        var tieDay = columns.FindIndex(c => c.DayId == standing.EffectiveTieBreakDayId);
        var ranked = Rank(teams.Values.ToList(), standing.TieBreak, tieDay, outOfCompetition);
        var result = ranked.Select(r => new TeamStandingTeam(
                r.Tally.Key, r.Place, r.Tally.Total, r.Tally.DayTotals.ToList(),
                r.Tally.Members.Values
                    .Select(m => m.ToMember(data.People))
                    .OrderByDescending(m => m.CountedPoints)
                    .ThenBy(m => m.FullName, StringComparer.CurrentCulture)
                    .ToList(),
                r.Tally.TeamResults
                    .OrderBy(t => columns.FindIndex(c => c.DayId == t.DayId))
                    .ThenByDescending(t => t.Counted)
                    .ThenByDescending(t => t.Points)
                    .ToList(),
                outOfCompetition.Contains(r.Tally.Key)))
            .ToList();

        return new TeamStandingResult(
            columns.Select(c => new TeamStandingColumnDay(c.DayId, c.Number, c.Date)).ToList(),
            result,
            mixed,
            warnings.Distinct().ToList());
    }

    private static decimal? Round(decimal? points) =>
        points is { } p ? Math.Round(p, PointDecimals, MidpointRounding.AwayFromZero) : null;

    /// <summary>A team result's points split equally between its runners, to the cent: the first runners (leg order) take
    /// the odd cents, so the shares add up to the points exactly (100 between three: 33.34, 33.33, 33.33).</summary>
    public static IReadOnlyList<decimal> Shares(decimal points, int runners)
    {
        if (runners <= 0)
            return [];
        var cents = (long)Math.Round(points * 100m, MidpointRounding.AwayFromZero);
        var (each, odd) = (cents / runners, cents % runners);
        return Enumerable.Range(0, runners).Select(i => (each + (i < odd ? 1 : 0)) / 100m).ToList();
    }

    // Places: by the total (more first), then the tie-break; teams equal on both share the place («1, 1, 3»). A team
    // without a counted point follows the placed ones, unplaced, by name. A team out of competition takes no place (the
    // others close up) and goes to the very end, by its total.
    private static List<(TeamTally Tally, int? Place)> Rank(
        List<TeamTally> teams, TeamTieBreak tieBreak, int tieDay, IReadOnlySet<TeamKey> outOfCompetition)
    {
        var scoring = teams.Where(t => t.Total > 0).ToList();
        var longest = scoring.Count == 0 ? 0 : scoring.Max(t => t.LongestPlace);
        var vectors = scoring.ToDictionary(t => t, t => t.TieVector(tieBreak, tieDay, longest));
        int Compare(TeamTally a, TeamTally b)
        {
            var byTotal = b.Total.CompareTo(a.Total);
            if (byTotal != 0)
                return byTotal;
            var (va, vb) = (vectors[a], vectors[b]);
            for (var i = 0; i < va.Length; i++)
                if (va[i] != vb[i])
                    return vb[i].CompareTo(va[i]);
            return 0;
        }

        var ordered = scoring
            .OrderBy(t => t, Comparer<TeamTally>.Create(Compare))
            .ThenBy(t => t.Key.Label, StringComparer.CurrentCulture)
            .ToList();
        var result = new List<(TeamTally, int?)>(teams.Count);
        var outside = new List<(TeamTally, int?)>();
        var (placed, previous, previousPlace) = (0, (TeamTally?)null, (int?)null);
        foreach (var team in ordered)
        {
            if (outOfCompetition.Contains(team.Key))
            {
                outside.Add((team, null));
                continue;
            }
            placed++;
            var place = previous is not null && Compare(previous, team) == 0 ? previousPlace : placed;
            result.Add((team, place));
            (previous, previousPlace) = (team, place);
        }
        IEnumerable<(TeamTally, int?)> Pointless(bool outOfCompetitionToo) => teams
            .Where(t => t.Total <= 0 && outOfCompetition.Contains(t.Key) == outOfCompetitionToo)
            .OrderBy(t => t.Key.Label, StringComparer.CurrentCulture)
            .Select(t => (t, (int?)null));
        result.AddRange(Pointless(outOfCompetitionToo: false));
        result.AddRange(outside);
        result.AddRange(Pointless(outOfCompetitionToo: true));
        return result;
    }
}
