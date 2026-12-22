using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>A rogaine runner as the composition rules see them (sex and birth date may be unknown).</summary>
public sealed record TeamCompositionMember(string Name, Sex? Sex, DateTimeOffset? BirthDate);

public enum TeamCompositionIssueKind
{
    /// <summary>Not 2–3 runners; <see cref="TeamCompositionIssue.Value"/> = how many.</summary>
    Size,
    NoWoman,
    NoMan,
    /// <summary>A man in a women's team.</summary>
    HasMan,
    /// <summary>A runner younger than 16; the value is their age.</summary>
    Under16,
    /// <summary>A runner older than the group allows; the value is their age, the limit the group's bound.</summary>
    TooOld,
    TooYoung,
    /// <summary>A race of 12 hours or longer and nobody of 18 or older in the team.</summary>
    NoAdult
}

/// <summary>One broken rule; <see cref="Member"/> is blank when it is about the whole team.</summary>
public sealed record TeamCompositionIssue(TeamCompositionIssueKind Kind, string Member = "", int Value = 0, int Limit = 0);

/// <summary>
/// Whether a rogaine team (a team without legs) is made up as the rules ask (Правила, розд. XII): 2–3 runners, a mixed
/// team of both sexes, nobody under 16, the ages of the group, an adult on a race of 12 hours or longer. Ages are those on
/// the day of the start (<see cref="AgeOnDayRule"/>); nothing is judged from an unknown value. Shown on «Команди» and in
/// the day readiness check — the team's result stands, the judges decide.
/// </summary>
public sealed record TeamComposition(IReadOnlyList<TeamCompositionIssue> Issues)
{
    public const int MinSize = 2;
    public const int MaxSize = 3;
    public const int MinRunnerAge = 16;
    public const int AdultAge = 18;

    private static readonly TimeSpan LongRace = TimeSpan.FromHours(12);

    public bool IsBroken => Issues.Count > 0;

    /// <param name="members">The runners who count for the team («поза конкурсом» left out).</param>
    public static TeamComposition Check(
        IDisciplineStrategy strategy, string? groupName, int? timeLimitSeconds, DateTimeOffset? day,
        IReadOnlyCollection<TeamCompositionMember> members)
    {
        ArgumentNullException.ThrowIfNull(members);
        var issues = new List<TeamCompositionIssue>();
        if (members.Count is < MinSize or > MaxSize)
            issues.Add(new(TeamCompositionIssueKind.Size, Value: members.Count));

        var sex = GroupName.Parse(groupName).Sex;
        if (sex == GroupSex.Mixed && members.Count > 0)
        {
            if (members.All(m => m.Sex == Sex.Male))
                issues.Add(new(TeamCompositionIssueKind.NoWoman));
            else if (members.All(m => m.Sex == Sex.Female))
                issues.Add(new(TeamCompositionIssueKind.NoMan));
        }
        foreach (var m in members.Where(m => SexRules.Violates(m.Sex, sex)))
            issues.Add(new(TeamCompositionIssueKind.HasMan, m.Name));

        if (day is not { } date)
            return new TeamComposition(issues);

        var start = DateOnly.FromDateTime(date.Date);
        var rule = AgeOnDayRule.For(strategy, groupName, day);
        foreach (var m in members)
        {
            if (AgeOnDayRule.AgeRange(m.BirthDate, start) is { } age && age.High < MinRunnerAge)
                issues.Add(new(TeamCompositionIssueKind.Under16, m.Name, age.High, MinRunnerAge));
            if (rule?.Check(m.BirthDate) is { } breach)
                issues.Add(new(breach.TooOld ? TeamCompositionIssueKind.TooOld : TeamCompositionIssueKind.TooYoung,
                    m.Name, breach.Age, breach.Bound));
        }
        if (timeLimitSeconds >= LongRace.TotalSeconds && members.Count > 0
            && members.All(m => AgeOnDayRule.AgeRange(m.BirthDate, start) is { } age && age.High < AdultAge))
            issues.Add(new(TeamCompositionIssueKind.NoAdult));
        return new TeamComposition(issues);
    }
}
