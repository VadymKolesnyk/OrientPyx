using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>A relay runner as the composition rules see them: sex and birth year (either may be unknown).</summary>
public readonly record struct RelayCompositionMember(Sex? Sex, int? BirthYear);

/// <summary>
/// What a relay team's group asks of its runners, and whether the team meets it: the least sum of the runners' ages
/// (<see cref="Entities.Group.MinAgeSum"/>, «Ж135»; age = the competition's year minus the birth year) and the sex the
/// group name gives (<see cref="GroupName"/>) — a mixed team («МІКС») needs a woman, a women's team only women, a men's
/// team takes anyone. Only the runners on legs count. Nothing is judged from an unknown value. A breach is shown on
/// «Команди» and in the day readiness check; the team's result stands.
/// </summary>
public sealed record RelayComposition(int? AgeSum, int? MinAgeSum, bool AgeSumUnknown, bool NoWoman, bool HasMan)
{
    /// <summary>The runners' ages add up to less than the group's minimum.</summary>
    public bool AgeSumTooLow => AgeSum is { } sum && MinAgeSum is { } min && sum < min;

    /// <summary>Some rule is broken (the red cell).</summary>
    public bool IsBroken => AgeSumTooLow || NoWoman || HasMan;

    /// <summary>
    /// Checks a team of the group <paramref name="groupName"/> with its minimum age sum; null when the group asks
    /// nothing (no minimum, and a men's group or a name without a sex).
    /// </summary>
    public static RelayComposition? Check(
        string? groupName, int? minAgeSum, int competitionYear, IReadOnlyCollection<RelayCompositionMember> runners)
    {
        ArgumentNullException.ThrowIfNull(runners);
        var sex = GroupName.Parse(groupName).Sex;
        if (minAgeSum is null && sex is not (GroupSex.Female or GroupSex.Mixed))
            return null;

        int? sum = null;
        var unknown = false;
        if (minAgeSum is not null && runners.Count > 0)
        {
            if (runners.All(r => r.BirthYear is not null))
                sum = runners.Sum(r => competitionYear - r.BirthYear!.Value);
            else
                unknown = true;
        }
        // A mixed team with only men — judged only when every runner's sex is known.
        var noWoman = sex == GroupSex.Mixed && runners.Count > 0 && runners.All(r => r.Sex == Sex.Male);
        var hasMan = sex == GroupSex.Female && runners.Any(r => r.Sex == Sex.Male);
        return new RelayComposition(sum, minAgeSum, unknown, noWoman, hasMan);
    }
}
