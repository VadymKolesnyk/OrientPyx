using OrientPyx.BusinessLogic.Disciplines;
using OrientPyx.BusinessLogic.Entities;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// The age window of a rogaine group: read from its name («Ч23» — up to 23, «МІКС 45» — from 45, both inclusive) and
/// judged by the age <b>on the day of the start</b> (Правила, розд. XII, п. 4), unlike the other formats, which go by the
/// birth year (<see cref="Group.CheckAgeWindow"/>). It replaces the birth-year check for such a group. A birth date of
/// 1 January is usually just a known year, so it is judged only when no birthday in that year would do.
/// </summary>
public sealed record AgeOnDayRule(int? MinAge, int? MaxAge, DateOnly Day)
{
    /// <summary>The group's rule; null when the format goes by the birth year, the name gives no age window («Ч», «Ч21»,
    /// «Абсолют») or the day has no date.</summary>
    public static AgeOnDayRule? For(IDisciplineStrategy strategy, string? groupName, DateTimeOffset? day)
    {
        ArgumentNullException.ThrowIfNull(strategy);
        if (strategy.Competitors != CompetitorModel.Team || day is not { } date)
            return null;
        var (min, max) = Group.AgeLimits(groupName);
        return min is null && max is null ? null : new AgeOnDayRule(min, max, DateOnly.FromDateTime(date.Date));
    }

    /// <summary>The age breach of a person born on <paramref name="birthDate"/>; null when they fit or it is not known.</summary>
    public AgeOnDayViolation? Check(DateTimeOffset? birthDate)
    {
        if (AgeRange(birthDate, Day) is not { } age)
            return null;
        if (MaxAge is { } max && age.Low > max)
            return new AgeOnDayViolation(TooOld: true, age.Low, max);
        if (MinAge is { } min && age.High < min)
            return new AgeOnDayViolation(TooOld: false, age.High, min);
        return null;
    }

    /// <summary>Full years on the day: one value for a full birth date, two for a known year only (1 January); null
    /// without a date.</summary>
    public static (int Low, int High)? AgeRange(DateTimeOffset? birthDate, DateOnly day)
    {
        if (birthDate is not { } stamp)
            return null;
        var born = DateOnly.FromDateTime(stamp.Date);
        return born is { Month: 1, Day: 1 }
            ? (Years(new DateOnly(born.Year, 12, 31), day), Years(born, day))
            : (Years(born, day), Years(born, day));
    }

    private static int Years(DateOnly born, DateOnly day)
    {
        var years = day.Year - born.Year;
        return (day.Month, day.Day).CompareTo((born.Month, born.Day)) < 0 ? years - 1 : years;
    }
}

/// <summary>A person outside a group's age window on the day of the start: their age and the breached bound.</summary>
public sealed record AgeOnDayViolation(bool TooOld, int Age, int Bound);
