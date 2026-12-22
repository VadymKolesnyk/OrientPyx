using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>What a group name says about who runs in it: men («Ч21»), women («Ж14») or a mixed team («МІКС12»).</summary>
public enum GroupSex
{
    Male,
    Female,
    Mixed
}

/// <summary>
/// What a standard orienteering group name says, read by one pure function shared by the age window
/// (<see cref="Entities.Group.DeriveAgeWindow"/>), the draw's lane order (<see cref="Services.StartGroupOrder"/>), the
/// group's sex (<see cref="SexRules"/>) and the minimum age sum of a veterans' relay:
/// <list type="bullet">
/// <item>«МІКС» / «MIX» first → <see cref="GroupSex.Mixed"/> («МІКС12», «MIX 105»);</item>
/// <item>else a letter followed by a digit: Ж / W → <see cref="GroupSex.Female"/>, Ч / М / M → <see cref="GroupSex.Male"/>
/// («Ж21А», «M21E», «W35»; a space before the number is allowed: «Ч 23»); «Д» is not a sex — «Діти 10», «Дорослі»;</item>
/// <item>the letter alone or with «О» — the adult and the open class of a rogaine (Правила, Додаток 21): «Ч», «ЖО»,
/// «Ч О» (Ukrainian letters only: a bare «W» or «M» may be any class);</item>
/// <item>anything else (OPEN, Kids, «Відкрита») → no sex, no number.</item>
/// </list>
/// The number right after the prefix is an age, or — when it is 100 or more — the minimum sum of the team's ages
/// («Ж135»: a veterans' relay of three whose ages add up to at least 135), never an age.
/// Case and look-alike Latin / Cyrillic letters do not matter (<see cref="TextKey"/>).
/// </summary>
public sealed record GroupName(GroupSex? Sex, int? Number, string Suffix)
{
    /// <summary>From this number on, the number of a group name is a sum of ages, not an age.</summary>
    public const int AgeSumThreshold = 100;

    // «О» of the open class, as TextKey folds it (Cyrillic and Latin look-alikes are one).
    private static readonly string OpenClass = TextKey.Of("О");

    /// <summary>A name that says nothing (no sex, no number).</summary>
    public static readonly GroupName None = new(null, null, string.Empty);

    /// <summary>The age the name gives («Ж14» → 14); null without a number or for a sum of ages.</summary>
    public int? Age => Number is { } n && n < AgeSumThreshold ? n : null;

    /// <summary>The minimum sum of the team's ages the name gives («Ж135» → 135); null otherwise.</summary>
    public int? AgeSum => Number is { } n && n >= AgeSumThreshold ? n : null;

    /// <summary>Reads a group name (see the type's summary).</summary>
    public static GroupName Parse(string? name)
    {
        var key = TextKey.Of(name);
        if (key.Length == 0)
            return None;

        GroupSex? sex;
        int position;
        // «МІКС» folds to «MIKC» (look-alike letters), «MIX» stays; either may be followed by a space.
        if (key.StartsWith("MIKC", StringComparison.Ordinal))
            (sex, position) = (GroupSex.Mixed, 4);
        else if (key.StartsWith("MIX", StringComparison.Ordinal))
            (sex, position) = (GroupSex.Mixed, 3);
        else
        {
            sex = key[0] switch
            {
                'Ж' or 'W' => GroupSex.Female,
                'Ч' or 'M' => GroupSex.Male,
                _ => null
            };
            if (sex is null)
                return None;
            position = 1;
            var rest = key[1..].TrimStart(' ');
            if ((rest.Length == 0 || rest == OpenClass) && key[0] is 'Ч' or 'Ж')
                return new GroupName(sex, null, rest);
            if (rest.Length == 0 || !char.IsAsciiDigit(rest[0]))
                return None;
        }

        if (position < key.Length && key[position] == ' ')
            position++;
        var start = position;
        while (position < key.Length && char.IsAsciiDigit(key[position]))
            position++;
        int? number = position > start && int.TryParse(key.AsSpan(start, Math.Min(position - start, 6)), out var n) ? n : null;
        return new GroupName(sex, number, key[position..]);
    }
}
