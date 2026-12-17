using OrientPyx.BusinessLogic.Entities;

namespace OrientPyx.BusinessLogic.Services.Results;

/// <summary>
/// The rule of «Очки» a group's results are scored by on a day — the one lookup the day calculator (individual and relay
/// points) and the team standings' «група без правила» warning share: the group's own rule (<see cref="Guid.Empty"/> =
/// explicitly none), else the competition's default; an id the rules do not know scores nothing.
/// </summary>
public static class GroupPointsRule
{
    /// <summary>The rule id the group uses on the day; null or <see cref="Guid.Empty"/> = none.</summary>
    public static Guid? RuleIdOf(GroupDaySettings? settings, CompetitionInfo? info) =>
        settings?.PointsRuleId ?? info?.DefaultPointsRuleId;

    /// <summary>The rule the group's results are scored by; null = no points.</summary>
    public static PointsRule? RuleOf(GroupDaySettings? settings, CompetitionInfo? info, IReadOnlyDictionary<Guid, PointsRule> rules) =>
        RuleIdOf(settings, info) is { } id && id != Guid.Empty && rules.TryGetValue(id, out var rule) ? rule : null;
}
