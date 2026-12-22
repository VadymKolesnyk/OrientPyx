using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>A ranking of a day's teams: a group's own (<see cref="GroupId"/>) or an additional one (<see cref="RankingId"/>).</summary>
public readonly record struct TeamRankingKey(Guid? RankingId, Guid? GroupId)
{
    public static TeamRankingKey OfGroup(Guid groupId) => new(null, groupId);

    public static TeamRankingKey Additional(Guid rankingId) => new(rankingId, null);

    /// <summary>The ranking a stored row adds its group to.</summary>
    public static TeamRankingKey Of(TeamRankingGroup row) =>
        row.RankingId is { } id ? Additional(id) : new TeamRankingKey(null, row.TargetGroupId);

    /// <summary>The id behind the key, whichever kind it is.</summary>
    public Guid Id => RankingId ?? GroupId ?? Guid.Empty;
}

/// <summary>Why a group's teams cannot count in a ranking: they ran under other conditions, so their «Бали» do not
/// compare.</summary>
[Flags]
public enum TeamRankingMismatch
{
    None = 0,
    Discipline = 1,
    Controls = 2,
    TimeLimit = 4,
    Penalty = 8,
    MaxLate = 16,
    PunchInterval = 32
}

/// <summary>One ranking of the day as it is counted.</summary>
/// <param name="GroupIds">The groups whose teams count, the ranking's own group first.</param>
/// <param name="Rejected">The groups added to it that do not count, and why.</param>
public sealed record TeamRankingInfo(
    TeamRankingKey Key,
    string Name,
    IReadOnlyList<Guid> GroupIds,
    IReadOnlyDictionary<Guid, TeamRankingMismatch> Rejected)
{
    public bool IsAdditional => Key.RankingId is not null;

    /// <summary>True when the ranking differs from the group's plain results: it is an additional one with a group in it,
    /// or another group's teams count in it.</summary>
    public bool IsCombined => IsAdditional ? GroupIds.Count > 0 : GroupIds.Count > 1;

    /// <summary>Every group added by hand, counted or not (the page's check marks).</summary>
    public bool Lists(Guid groupId) => GroupIds.Contains(groupId) || Rejected.ContainsKey(groupId);
}

/// <summary>A team's place in a ranking other than its own group's.</summary>
/// <param name="AwardedRank">The rank the place earns there; null in an additional ranking.</param>
/// <param name="ScoresPoints">The runner's «Очки» are by this place.</param>
public sealed record TeamRankingPlace(
    TeamRankingKey Key, string Name, int Place, string? AwardedRank = null, bool ScoresPoints = false);

/// <summary>A day's rankings as «Заліки» shows them.</summary>
/// <param name="Groups">The day's groups with a team format, in the day's order.</param>
/// <param name="Rankings">The groups' own rankings, then the additional ones.</param>
/// <param name="PointsRanking">Per group the ranking its «Очки» are by; a group not listed uses its own.</param>
public sealed record TeamRankingsData(
    IReadOnlyList<TeamRankingGroupRow> Groups,
    IReadOnlyList<TeamRankingInfo> Rankings,
    IReadOnlyDictionary<Guid, TeamRankingKey> PointsRanking)
{
    public static readonly TeamRankingsData Empty = new([], [], new Dictionary<Guid, TeamRankingKey>());
}

/// <summary>A group of the day with a team format and how many teams it has.</summary>
public sealed record TeamRankingGroupRow(Guid GroupId, string Name, int TeamCount);

/// <summary>One link of a ranking: the teams of <see cref="GroupId"/> count in <see cref="Ranking"/>.</summary>
public sealed record TeamRankingLink(TeamRankingKey Ranking, Guid GroupId);

/// <summary>
/// A change of a day's rankings, applied in one transaction. Only what is listed is touched, so two computers editing
/// different cells do not undo each other.
/// </summary>
public sealed record TeamRankingChanges
{
    /// <summary>Additional rankings to add, or — by id — to rename and move.</summary>
    public IReadOnlyList<TeamRanking> Save { get; init; } = [];

    /// <summary>Additional rankings to delete with everything in them.</summary>
    public IReadOnlyList<Guid> Delete { get; init; } = [];

    public IReadOnlyList<TeamRankingLink> Add { get; init; } = [];

    public IReadOnlyList<TeamRankingLink> Remove { get; init; } = [];

    /// <summary>«Очки за заліком» of a group: one of the rankings it counts in, or its own.</summary>
    public IReadOnlyList<TeamRankingLink> Points { get; init; } = [];

    public bool IsEmpty => Save.Count + Delete.Count + Add.Count + Remove.Count + Points.Count == 0;
}

/// <summary>What a change of an additional ranking's name came to.</summary>
public enum TeamRankingNameResult
{
    Saved,
    Blank,
    Taken
}

/// <summary>
/// «Запропонувати»: which groups' teams also count in which group's ranking, by the names — an older veterans' class in
/// every younger one (Ч65 → Ч55 → Ч45), a younger youth class in every older one (Ч20 → Ч23), and every age class in the
/// adult and the open class of its sex (Ч, Ч21, ЧО); the adult class in the open one. Правила, розд. XII, пп. 4, 13.2.
/// </summary>
public static class TeamRankingSuggestion
{
    public static IReadOnlyList<TeamRankingLink> For(IEnumerable<TeamRankingGroupRow> groups)
    {
        var named = groups.Select(g => (g.GroupId, Class: ClassOf(g.Name))).Where(g => g.Class is not null)
            .Select(g => (g.GroupId, Class: g.Class!.Value)).ToList();
        return (from target in named
                from source in named
                where target.GroupId != source.GroupId && Includes(target.Class, source.Class)
                select new TeamRankingLink(TeamRankingKey.OfGroup(target.GroupId), source.GroupId)).ToList();
    }

    private readonly record struct AgeClass(GroupSex Sex, bool IsOpen, int? Min, int? Max);

    private static AgeClass? ClassOf(string name)
    {
        var parsed = GroupName.Parse(name);
        if (parsed.Sex is not { } sex || parsed.AgeSum is not null)
            return null;
        var (min, max) = Group.AgeLimits(name);
        return new AgeClass(sex, parsed.Number is null && parsed.Suffix.Trim().Length > 0, min, max);
    }

    private static bool Includes(AgeClass target, AgeClass source)
    {
        if (target.Sex != source.Sex)
            return false;
        if (target.Min is { } from)
            return source.Min > from;
        if (target.Max is { } to)
            return source.Max < to;
        // The adult class takes every age class, the open one the adult class too.
        return source.Min is not null || source.Max is not null || (target.IsOpen && !source.IsOpen);
    }
}
