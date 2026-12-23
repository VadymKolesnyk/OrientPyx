namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// Finding a competition group by the name an imported file gives it: as <see cref="TextKey"/> compares names and, failing
/// that, without looking at spaces («Ч 21» = «Ч21»).
/// </summary>
public static class GroupNameMatch
{
    // The first letters of a group for men / women in other languages (as TextKey folds them: Latin capitals).
    private static readonly HashSet<string> Men = ["Ч", "M", "H", "MEN", "MAN"];
    private static readonly HashSet<string> Women = ["Ж", "W", "F", "D", "WOMEN", "WOMAN"];

    /// <summary>The name's key without spaces.</summary>
    public static string Key(string? name) => TextKey.Of(name).Replace(" ", string.Empty, StringComparison.Ordinal);

    public static bool Same(string? a, string? b) => string.Equals(Key(a), Key(b), StringComparison.Ordinal);

    /// <summary>The group named <paramref name="name"/>: an exact name wins over one that differs in spaces.</summary>
    public static T? Find<T>(IEnumerable<T> groups, string? name, Func<T, string> nameOf) where T : class
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        T? loose = null;
        foreach (var group in groups)
        {
            if (TextKey.Same(nameOf(group), name))
                return group;
            if (loose is null && Same(nameOf(group), name))
                loose = group;
        }
        return loose;
    }

    /// <summary>The existing group a new name probably means — the same class written with another language's letter
    /// («M21» → «Ч21», «W 18» → «Ж18»); null when there is none.</summary>
    public static string? Suggest(string name, IEnumerable<string> existing)
    {
        if (Split(name) is not { } wanted)
            return null;
        return existing.FirstOrDefault(g => Split(g) is { } own && own == wanted);
    }

    private static (char Sex, string Tail)? Split(string name)
    {
        var key = string.Concat(Key(name).Where(char.IsLetterOrDigit));
        var letters = string.Concat(key.TakeWhile(char.IsLetter));
        var rest = key[letters.Length..];
        if (rest.Length == 0)
            return null;
        return Men.Contains(letters) ? ('M', rest) : Women.Contains(letters) ? ('W', rest) : null;
    }
}
