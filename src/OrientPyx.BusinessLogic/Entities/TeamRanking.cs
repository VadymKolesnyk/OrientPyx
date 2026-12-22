namespace OrientPyx.BusinessLogic.Entities;

/// <summary>
/// An additional ranking («залік») of a day's teams that is no group's own («Абсолют») — Правила, розд. XII, п. 13.2.
/// Every group with a team format has its own ranking without a row here; which groups' teams count in either is
/// <see cref="TeamRankingGroup"/>.
/// </summary>
public class TeamRanking
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Owning <see cref="EventDay"/> id (foreign key by convention; no navigation).</summary>
    public Guid EventDayId { get; set; }

    public string Name { get; set; } = string.Empty;

    /// <summary>The place among the day's additional rankings (they print after the groups).</summary>
    public int Order { get; set; }
}
