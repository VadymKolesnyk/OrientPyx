namespace OrientPyx.BusinessLogic.Entities;

/// <summary>
/// A competition-level group (e.g. "М21", "Ж14", "Відкрита"). Groups belong to the whole
/// competition, not a single day; a group's presence on a given day is expressed by a
/// <see cref="GroupDaySettings"/> row referencing it.
/// </summary>
public class Group
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Display name; unique per competition (case-insensitive).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>
    /// Base start-entry fee for this group, shared across every day the group runs (entry fees are a
    /// group-level, not per-day, concern). Null = unset. Edited on the «Стартові внески» page and summed
    /// into each member's total entry fee on the participants table.
    /// </summary>
    public decimal? EntryFee { get; set; }

    /// <summary>
    /// Earliest birth year a member may have, inclusive ("не старше" — born this year or later). Null = no lower
    /// bound. A participant born before this year falls outside the group's age window. Group-level (shared
    /// across days), but editable from any day's groups grid.
    /// </summary>
    public int? MinBirthYear { get; set; }

    /// <summary>
    /// Latest birth year a member may have, inclusive ("не молодше" — born this year or earlier). Null = no upper
    /// bound. A participant born after this year falls outside the group's age window. Group-level, like
    /// <see cref="MinBirthYear"/>.
    /// </summary>
    public int? MaxBirthYear { get; set; }

    /// <summary>
    /// A veterans' relay: the least sum of the runners' ages («Ж135» → 135; age = the competition's year minus the birth
    /// year). Null = no minimum. Group-level like the age window, derived from the name when the group is created
    /// (<see cref="DeriveMinAgeSum"/>); a team below it is shown on «Команди» and in the day readiness check — its result
    /// stands (<see cref="Models.RelayComposition"/>).
    /// </summary>
    public int? MinAgeSum { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;

    /// <summary>
    /// Derives a default age window from a standard orienteering group name and the competition's start year. A men's
    /// or women's name with an age (<see cref="Models.GroupName"/>: «М16», «Ж14», «W21», «M35») encodes an age class:
    /// <list type="bullet">
    /// <item>21 → no restriction (the open/elite class).</item>
    /// <item>below 21 (a youth class, e.g. 16) → members must be &lt;b&gt;younger&lt;/b&gt; than that age, i.e. born in
    /// &lt;c&gt;startYear - age&lt;/c&gt; or later → <see cref="MaxBirthYear"/> = null, <see cref="MinBirthYear"/> set.</item>
    /// <item>above 21 (a veteran class, e.g. 35) → members must be &lt;b&gt;older&lt;/b&gt; than that age, i.e. born in
    /// &lt;c&gt;startYear - age&lt;/c&gt; or earlier → <see cref="MinBirthYear"/> = null, <see cref="MaxBirthYear"/> set.</item>
    /// </list>
    /// Any other name (no recognised letter, no number, «Відкрита», a mixed team «МІКС12») gets no restriction, and so does
    /// a number of 100 or more — that is the minimum sum of a relay team's ages («Ж135»), not an age.
    /// Returns the computed (min, max) bounds; applied at group creation only — never overwrites an
    /// existing window.
    /// </summary>
    /// <summary>The minimum sum of ages a group name gives («Ж135», «МІКС 165» → 135 / 165); null for any other name.</summary>
    public static int? DeriveMinAgeSum(string? name) => Models.GroupName.Parse(name).AgeSum;

    public static (int? MinBirthYear, int? MaxBirthYear) DeriveAgeWindow(string? name, int startYear)
    {
        var parsed = Models.GroupName.Parse(name);
        if (parsed.Sex is not (Models.GroupSex.Male or Models.GroupSex.Female) || parsed.Age is not { } age || age == 21)
            return (null, null);

        // Birth year of someone who turns `age` during the competition year.
        var boundary = startYear - age;
        return age < 21
            ? (boundary, null)   // youth: born this year or later (younger than the age)
            : (null, boundary);  // veteran: born this year or earlier (older than the age)
    }

    /// <summary>
    /// True when a participant born in <paramref name="birthYear"/> falls OUTSIDE the age window
    /// [<paramref name="minBirthYear"/>, <paramref name="maxBirthYear"/>] (both inclusive, either bound
    /// optional). A null <paramref name="birthYear"/> never violates (an unknown birth date can't be
    /// judged). With no bounds set, nothing violates. Shared rule for the participant-table highlight.
    /// </summary>
    public static bool ViolatesAgeWindow(int? birthYear, int? minBirthYear, int? maxBirthYear) =>
        CheckAgeWindow(birthYear, minBirthYear, maxBirthYear) is not null;

    /// <summary>
    /// Which bound of the age window a participant born in <paramref name="birthYear"/> breaches: too old (born before
    /// <paramref name="minBirthYear"/>) or too young (born after <paramref name="maxBirthYear"/>), with that bound; null
    /// when within the window or the year is unknown (<see cref="ViolatesAgeWindow"/>).
    /// </summary>
    public static AgeViolation? CheckAgeWindow(int? birthYear, int? minBirthYear, int? maxBirthYear)
    {
        if (birthYear is not { } year)
            return null;
        if (minBirthYear is { } min && year < min)
            return new AgeViolation(TooOld: true, min);
        if (maxBirthYear is { } max && year > max)
            return new AgeViolation(TooOld: false, max);
        return null;
    }
}

/// <summary>An age-window breach: <see cref="TooOld"/> (born before the earliest allowed year) or too young (born after
/// the latest), and the breached <see cref="BoundYear"/>.</summary>
public sealed record AgeViolation(bool TooOld, int BoundYear);
