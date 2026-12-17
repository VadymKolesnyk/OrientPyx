using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>The regulations' standings the page fills in («Заповнити за регламентом»).</summary>
public enum TeamStandingTemplate
{
    /// <summary>«КЧУ дорослі, юніори»: 9 individual + 3 team results a day, team results decide a tie first; groups
    /// 20, 21Е and the 21 relays; teams of up to 12.</summary>
    KchuAdults,

    /// <summary>«КЧУ юнаки»: 12 individual results a day, no team ones, a tie by the places of one day (the long
    /// distance); groups 12–18; teams of up to 16.</summary>
    KchuYouth,

    /// <summary>«КЧУ ветерани»: 9 + 3, team results first on a tie; groups 35 and older and the relays by an age sum;
    /// teams of up to 12.</summary>
    KchuVeterans
}

/// <summary>
/// Fills a standing as a regulations' template says: the numbers, the tie-break, the team size, the team field and the
/// groups (read from the group names, <see cref="GroupName"/>). The points rules of the groups are not touched — they
/// are set on «Групи» (docs/team-standings-plan.md, «Рішення»).
/// </summary>
public static class TeamStandingTemplates
{
    public static void Apply(TeamStanding standing, TeamStandingTemplate template, IEnumerable<TeamStandingsGroupInfo> groups)
    {
        var (individual, team, tieBreak, maxMembers) = template switch
        {
            TeamStandingTemplate.KchuYouth => (12, 0, TeamTieBreak.PlacesSequenceOnDay, 16),
            _ => (9, 3, TeamTieBreak.TeamResultsThenIndividual, 12),
        };
        standing.TeamBy = TeamBy.Region;
        standing.UseTeamNumber = true;
        standing.IndividualCount = individual;
        standing.TeamResultCount = team;
        standing.TieBreak = tieBreak;
        standing.MaxMembers = maxMembers;
        standing.GroupIds = groups.OrderBy(g => g.Order).Where(g => Matches(template, GroupName.Parse(g.Name))).Select(g => g.Id).ToList();
    }

    /// <summary>Whether a group belongs to a template's standing.</summary>
    public static bool Matches(TeamStandingTemplate template, GroupName name)
    {
        if (name.Sex is null)
            return false;
        return template switch
        {
            // «Ж20», «Ч21Е» and the relays «Ж21» / «Ч21» — not «Ж21А» (another class).
            TeamStandingTemplate.KchuAdults =>
                (name.Age == 20 && name.Suffix.Length == 0) || (name.Age == 21 && (name.Suffix.Length == 0 || name.Suffix == Elite)),
            TeamStandingTemplate.KchuYouth => name.Age is 12 or 14 or 16 or 18 && name.Suffix.Length == 0,
            TeamStandingTemplate.KchuVeterans => name.Age >= 35 || name.AgeSum is not null,
            _ => false
        };
    }

    // «Е» of «Ч21Е», as GroupName reads it (Cyrillic and Latin look-alikes fold to one).
    private static readonly string Elite = TextKey.Of("Е");
}
