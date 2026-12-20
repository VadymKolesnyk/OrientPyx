namespace OrientPyx.BusinessLogic.Models;

/// <summary>What the competition has for the «Змагання → Естафета» menu (over all its days).</summary>
/// <param name="HasRelayGroups">Some group runs a relay on some day (the day's type or the group's own).</param>
/// <param name="HasNumberedVariants">Some number was handed a course variant (<c>LegCourseAssignment</c> with a code) —
/// a relay, or a scatter whose variants OCAD distributed between the numbers.</param>
/// <param name="HasRogaineGroups">Some group runs a team format without legs (rogaine) on some day — its teams are on
/// «Команди» too.</param>
public sealed record RelayMenuInfo(bool HasRelayGroups, bool HasNumberedVariants, bool HasRogaineGroups = false)
{
    public static RelayMenuInfo None { get; } = new(false, false);

    /// <summary>Some group runs teams (relay or rogaine): the «Команди» page has something to show.</summary>
    public bool HasTeamGroups => HasRelayGroups || HasRogaineGroups;
}
