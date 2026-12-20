using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.Relay;

/// <summary>
/// The team places of a day's links (team + leg, as stored, how many of the team's legs are filled, and the leg
/// number's course issue) — relay and rogaine teams alike — shared by the participant tables' team cells and the day
/// readiness check.
/// </summary>
internal static class TeamPlacements
{
    /// <summary>Whether the day runs a relay at all — a relay group (the day default or an override), or a team left in
    /// a group that runs no team format (a former relay day — its legs stay visible so they can be fixed).</summary>
    public static bool IsRelayDay(
        EventDay day, IReadOnlyCollection<Team> teams, IReadOnlyCollection<GroupDaySettings> settings,
        Func<DisciplineId, bool> isRelay, Func<DisciplineId, bool> isTeam) =>
        isRelay(day.DefaultDiscipline)
        || settings.Any(s => isRelay(s.DisciplineOverride ?? day.DefaultDiscipline))
        || teams.Any(t => settings.FirstOrDefault(s => s.GroupId == t.GroupId) is not { } gs
            || !isTeam(gs.DisciplineOverride ?? day.DefaultDiscipline));

    /// <summary>Whether the day has teams at all — a team-format group (rogaine, relay; the day default or an
    /// override) or a team.</summary>
    public static bool IsTeamDay(
        EventDay day, IReadOnlyCollection<Team> teams, IEnumerable<GroupDaySettings> settings,
        Func<DisciplineId, bool> isTeam) =>
        teams.Count > 0
        || isTeam(day.DefaultDiscipline)
        || settings.Any(s => isTeam(s.DisciplineOverride ?? day.DefaultDiscipline));

    /// <summary>
    /// Each team runner's place, keyed by link id (the day's links on a team only). <paramref name="legCourses"/> null
    /// when no group of the day takes its courses «за номером етапу».
    /// </summary>
    public static Dictionary<Guid, TeamPlacement> Build(
        EventDay day,
        IEnumerable<ParticipantDay> links,
        IReadOnlyCollection<Team> teams,
        IEnumerable<GroupDaySettings> settings,
        LegCourseCheck? legCourses,
        Func<DisciplineId, bool> isRelay)
    {
        var byLink = new Dictionary<Guid, TeamPlacement>();
        if (teams.Count == 0)
            return byLink;
        var teamsById = teams.ToDictionary(t => t.Id);
        var legCounts = LegCounts(day, settings, isRelay);
        var dayLinks = links.Where(l => l.EventDayId == day.Id && l.TeamId is not null).ToList();
        var legsByTeam = dayLinks.Where(l => l.Leg is not null)
            .GroupBy(l => l.TeamId!.Value)
            .ToDictionary(g => g.Key, g => g.Select(l => l.Leg!.Value).ToHashSet());
        foreach (var link in dayLinks)
        {
            if (!teamsById.TryGetValue(link.TeamId!.Value, out var team))
                continue;
            var legCount = legCounts.TryGetValue(team.GroupId, out var count) ? count : 1;
            byLink[link.Id] = new TeamPlacement(team.Id, team.Number, team.Name, link.Leg, legCount)
            {
                FilledLegs = legsByTeam.TryGetValue(team.Id, out var legs) ? legs.Count(l => l >= 1 && l <= legCount) : 0,
                CourseIssue = link.Leg is { } leg && leg >= 1 && leg <= legCount ? legCourses?.IssueOf(team, leg) : null
            };
        }
        return byLink;
    }

    /// <summary>Each group's leg count on the day: at least 1 in a relay group, 0 in any other (a rogaine team has no
    /// legs).</summary>
    public static Dictionary<Guid, int> LegCounts(
        EventDay day, IEnumerable<GroupDaySettings> settings, Func<DisciplineId, bool> isRelay) =>
        settings.GroupBy(s => s.GroupId).ToDictionary(g => g.Key, g =>
            isRelay(g.First().DisciplineOverride ?? day.DefaultDiscipline) ? Math.Max(1, g.First().LegCount ?? 1) : 0);
}
