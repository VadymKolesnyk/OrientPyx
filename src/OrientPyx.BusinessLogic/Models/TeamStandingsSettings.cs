namespace OrientPyx.BusinessLogic.Models;

/// <summary>What makes a scoring team of the overall team standings (загальнокомандний залік): the participant's region,
/// club or ДЮСШ — plus, when the standing says so, the participant's «№ команди».</summary>
public enum TeamBy
{
    Region,
    Club,
    Dussh
}

/// <summary>How two teams with the same total are told apart (the regulations, Додаток 10). Only when every comparison is
/// equal do they share the place.</summary>
public enum TeamTieBreak
{
    /// <summary>More 1st places, then more 2nd places, … among the counted individual results of all the days.</summary>
    PlacesSequence,

    /// <summary>The same, on <see cref="TeamStanding.TieBreakDayId"/> only (the juniors: the long distance).</summary>
    PlacesSequenceOnDay,

    /// <summary>More 1st places in the counted team results (relays, a team rogaine), then more 1st individual places,
    /// then 2nd team places, 2nd individual places, and so on (the adults, the veterans).</summary>
    TeamResultsThenIndividual
}

/// <summary>Which of the two documents of a standing the page shows and exports.</summary>
public enum TeamStandingDocumentKind
{
    /// <summary>«Підсумковий протокол загальнокомандних результатів»: a row per team — the day sums, the total, the place.</summary>
    Summary,

    /// <summary>«Командний (списочний) протокол»: each team with its members and their results per day.</summary>
    List
}

/// <summary>A day of a standing, in column order, and whether it counts.</summary>
public sealed class TeamStandingDay
{
    public Guid DayId { get; set; }

    /// <summary>The day's number when saved — a label for a day removed since.</summary>
    public int DayNumber { get; set; }

    public bool Counted { get; set; } = true;
}

/// <summary>
/// One overall team standing of a competition («КЧУ (дорослі, юніори)», «КЧУ ветерани»): its teams, groups, days and
/// the regulations' numbers. It recomputes nothing — it adds up the «Очки» the groups' rules gave on each day
/// (<see cref="ParticipantDayResult.Points"/>, <see cref="TeamDayResult.Points"/>).
/// </summary>
public sealed class TeamStanding
{
    public Guid Id { get; set; } = Guid.NewGuid();

    public string Name { get; set; } = string.Empty;

    public TeamBy TeamBy { get; set; } = TeamBy.Region;

    /// <summary>A region (club, ДЮСШ) may send several teams: «№ команди» tells them apart. A blank number is a team of
    /// its own, not № 1.</summary>
    public bool UseTeamNumber { get; set; } = true;

    /// <summary>The groups whose results count. One list: on a day a group gives individual results or team results
    /// (a relay, a team rogaine) as its discipline that day says.</summary>
    public List<Guid> GroupIds { get; set; } = [];

    /// <summary>The days in column order (new days are added counted, removed ones dropped at load time).</summary>
    public List<TeamStandingDay> Days { get; set; } = [];

    /// <summary>A team's best individual results counted per day (9 for the adults, 12 for the juniors).</summary>
    public int IndividualCount { get; set; } = 9;

    /// <summary>A team's best team results (relays + team rogaines) counted per day; 0 = none count.</summary>
    public int TeamResultCount { get; set; } = 3;

    public TeamTieBreak TieBreak { get; set; } = TeamTieBreak.TeamResultsThenIndividual;

    /// <summary>The day of <see cref="TeamTieBreak.PlacesSequenceOnDay"/>; null = the first counted day.</summary>
    public Guid? TieBreakDayId { get; set; }

    /// <summary>The most members a team may have (12 / 16): a larger team is warned about and is out of competition (no
    /// place, the others close up) unless it is in <see cref="OversizedInCompetition"/>.</summary>
    public int? MaxMembers { get; set; }

    /// <summary>The teams over <see cref="MaxMembers"/> kept in the competition — «поза конкурсом» unticked next to
    /// their warning on the page — by <see cref="TeamKey.Id"/>.</summary>
    public List<string> OversizedInCompetition { get; set; } = [];

    /// <summary>«Публікувати онлайн»: the standing goes to the online results with the day's results.</summary>
    public bool PublishOnline { get; set; }

    /// <summary>The document the page shows.</summary>
    public TeamStandingDocumentKind Document { get; set; } = TeamStandingDocumentKind.Summary;

    public ProtocolOrientation Orientation { get; set; } = ProtocolOrientation.Landscape;

    public bool TableBorders { get; set; } = true;

    public bool PageFooter { get; set; } = true;

    // ── Header text. Blank ⇒ the competition's own value (the title: the document's own).

    public string CompetitionName { get; set; } = string.Empty;
    public string Title { get; set; } = string.Empty;
    public string Subtitle { get; set; } = string.Empty;
    public string Venue { get; set; } = string.Empty;
    public string CompetitionType { get; set; } = string.Empty;
    public string DateText { get; set; } = string.Empty;

    /// <summary>The day the tie-break of <see cref="TeamTieBreak.PlacesSequenceOnDay"/> looks at: the chosen one when it
    /// is counted, else the first counted day. Derived, so not stored.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    public Guid? EffectiveTieBreakDayId =>
        TieBreakDayId is { } chosen && Days.Any(d => d.Counted && d.DayId == chosen)
            ? chosen
            : Days.FirstOrDefault(d => d.Counted)?.DayId;
}

/// <summary>The team standings of a competition (one JSON row in the event DB) and the one the page shows.</summary>
public sealed class TeamStandingsSettings
{
    public List<TeamStanding> Standings { get; set; } = [];

    public Guid? SelectedId { get; set; }

    /// <summary>Brings each standing's day list in step with the competition's days: a new day is added counted at the
    /// end, a removed one dropped, the numbers refreshed.</summary>
    public void Reconcile(IReadOnlyList<EventDayRef> days)
    {
        foreach (var standing in Standings)
        {
            standing.Days.RemoveAll(d => days.All(x => x.Id != d.DayId));
            foreach (var day in days.OrderBy(d => d.Number))
            {
                var mine = standing.Days.FirstOrDefault(d => d.DayId == day.Id);
                if (mine is null)
                    standing.Days.Add(new TeamStandingDay { DayId = day.Id, DayNumber = day.Number, Counted = true });
                else
                    mine.DayNumber = day.Number;
            }
        }
    }
}

/// <summary>A day as a standing's settings need it: its id and number.</summary>
public readonly record struct EventDayRef(Guid Id, int Number);
