namespace OrientPyx.BusinessLogic.Entities;

/// <summary>
/// The teams of <see cref="GroupId"/> also count in a ranking of the day: an additional one (<see cref="RankingId"/>) or
/// another group's own (<see cref="TargetGroupId"/>) — exactly one of the two is set. A group always counts in its own
/// ranking; no row says so.
/// </summary>
public class TeamRankingGroup
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Owning <see cref="EventDay"/> id (foreign key by convention; no navigation).</summary>
    public Guid EventDayId { get; set; }

    /// <summary>The additional ranking (<see cref="TeamRanking"/>); null when it is a group's own.</summary>
    public Guid? RankingId { get; set; }

    /// <summary>The group whose own ranking it is; null for an additional one.</summary>
    public Guid? TargetGroupId { get; set; }

    /// <summary>The group whose teams are added.</summary>
    public Guid GroupId { get; set; }

    /// <summary>«Очки за заліком»: the group's teams get their «Очки» by the place in this ranking instead of their
    /// own group's. At most one row of a group on a day has it.</summary>
    public bool ScoresPoints { get; set; }
}
