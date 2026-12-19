using System.Globalization;
using System.Text.RegularExpressions;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.Operations;

/// <summary>
/// Guesses the field a CSV / Excel column holds from its values — for a table with no header row, and for the
/// columns whose captions name nothing the import knows (a header match is never overridden: the caller passes such
/// columns as taken and leaves their targets out). Pure: reads only the cells and the competition's names.
/// <para>
/// Every free column gets a score per free target, 0…1: the share of its non-blank values that look like the target,
/// weighed by how the column behaves (names and numbers are unique, clubs and groups repeat). The pairs are then taken
/// best score first, each column and each target once; under <see cref="MinScore"/> there is no guess. A value looks
/// like:
/// </para>
/// <list type="bullet">
/// <item>«Прізвище, ім'я» — 2–4 capitalised words of letters (Cyrillic or Latin, ' and - allowed), mostly unique. With
/// no such column, two neighbouring columns of single capitalised words become the surname («Прізвище, ім'я») and the
/// first name («Ім'я»), left to right; a patronymic column (-ович, -івна) is left alone.</item>
/// <item>«Номер» — whole numbers 1…9999 (or a relay «100.2»), unique; a run with few gaps counts most.</item>
/// <item>«Дата народження» — a date (dd.MM.yyyy, yyyy-MM-dd, dd/MM/yyyy) or a year from 1920 to four years ago.</item>
/// <item>«Чіп» — a SPORTident card number (<see cref="SiCard"/>) of 6+ digits; 5 digits count less, 4 or fewer little
/// (that is a bib). «0» (no chip) is ignored for the share, but a column that has it is a chip column: codes never
/// hold «0».</item>
/// <item>«Код ФСОУ» — unique codes of 3–6 digits; a column of exactly 5 digits with no «0» settles it (then it is not
/// a chip column), so does a leading zero; a column with a «0» is never codes.</item>
/// <item>«ДЮСШ» — text naming a sports school (ДЮСШ, СДЮСШОР, КДЮСШ…) in at least half of the values.</item>
/// <item>«Група» — a group of the competition, or a standard name (Ч21, Ж14, M21E — <see cref="GroupName"/>).</item>
/// <item>«Регіон» / «Клуб» — the competition's own; a region also by an oblast or city name («Київська обл.», «м. Львів»);
/// else a column of repeating text is taken for the club, with a low score.</item>
/// <item>«Розряд» — МСМК, ЗМС, МСУ, КМСУ, I…III, I-ю…III-ю, б/р (spelling variants folded).</item>
/// <item>«Член ФСОУ» — yes/no values (1/0, +/-, так/ні), at most two kinds.</item>
/// <item>«Оплата» — amounts (one of them at least 10), round or repeating.</item>
/// <item>An additional field — «Стать» (Ч/Ж, M/F, чол/жін) and any choice field by its options; a field named like a
/// phone or an e-mail by values of that form.</item>
/// </list>
/// Team, representative, coach and the relay targets are never guessed from values.
/// </summary>
public static class CsvContentGuesser
{
    /// <summary>The least score that makes a guess.</summary>
    public const double MinScore = 0.5;

    // How many rows are looked at: enough to see what a column holds, cheap for a long file.
    private const int SampleRows = 500;

    // The score of a surname / first-name column found as a neighbouring pair of single words.
    private const double NamePairScore = 0.75;

    /// <summary>The target → 0-based column guesses for the free columns of <paramref name="rows"/>.</summary>
    /// <param name="rows">The data rows (no header row).</param>
    /// <param name="columnCount">How many columns the table has.</param>
    /// <param name="targets">The targets still free (the rest are mapped already).</param>
    /// <param name="fields">The additional fields the import can fill (for the field targets among <paramref name="targets"/>).</param>
    /// <param name="context">The competition's groups, clubs and regions.</param>
    /// <param name="takenColumns">Columns already mapped (by header, by the user) — never guessed.</param>
    /// <param name="currentYear">This year (birth years end four years before it); the clock's year when null.</param>
    public static Dictionary<ImportTarget, int> Guess(
        IReadOnlyList<IReadOnlyList<string>> rows,
        int columnCount,
        IEnumerable<ImportTarget> targets,
        IReadOnlyList<ImportField>? fields = null,
        ImportGuessContext? context = null,
        IReadOnlyCollection<int>? takenColumns = null,
        int? currentYear = null)
    {
        var open = targets.Distinct().ToList();
        var known = new Known(context ?? ImportGuessContext.Empty, currentYear ?? DateTime.Today.Year, fields ?? []);
        var columns = Enumerable.Range(0, columnCount)
            .Where(c => takenColumns?.Contains(c) != true)
            .Select(c => Column.Of(rows, c))
            .OfType<Column>()
            .ToList();

        var candidates = new List<(int Column, ImportTarget Target, double Score)>();
        foreach (var column in columns)
            foreach (var target in open)
                if (Score(column, target, known) is var score and >= MinScore)
                    candidates.Add((column.Index, target, score));
        if (open.Contains(ImportTarget.FullName) && !candidates.Any(c => c.Target == ImportTarget.FullName))
            AddNamePair(columns, open, known, candidates);

        var map = new Dictionary<ImportTarget, int>();
        var used = new HashSet<int>();
        foreach (var (column, target, _) in candidates
                     .OrderByDescending(c => c.Score)
                     .ThenBy(c => c.Column)
                     .ThenBy(c => open.IndexOf(c.Target)))
        {
            if (map.ContainsKey(target) || used.Contains(column))
                continue;
            map[target] = column;
            used.Add(column);
        }
        return map;
    }

    // ── Scores ──

    private static double Score(Column c, ImportTarget target, Known k)
    {
        if (target.FieldKey is { Length: > 0 } key)
            return k.Fields.TryGetValue(key, out var field) ? FieldScore(c, field) : 0;
        return target.Key switch
        {
            nameof(ImportTarget.FullName) => c.Share(IsFullName) * Spread(c.Unique, 0.8),
            nameof(ImportTarget.Number) => NumberScore(c, k),
            nameof(ImportTarget.BirthDate) => BirthScore(c, k),
            nameof(ImportTarget.Group) => Math.Max(c.Share(k.Groups.Contains), 0.9 * c.Share(IsGroupName)),
            nameof(ImportTarget.Region) => Math.Max(0.95 * c.Share(k.Regions.Contains), 0.8 * c.Share(IsRegionName)),
            nameof(ImportTarget.Club) => Math.Max(0.95 * c.Share(k.Clubs.Contains), RepeatedTextScore(c)),
            nameof(ImportTarget.Chip) => ChipScore(c),
            nameof(ImportTarget.FsouCode) => FsouCodeScore(c),
            nameof(ImportTarget.Rank) => 0.95 * c.Share(IsRank),
            nameof(ImportTarget.IsFsouMember) => c.Distinct <= 2 ? 0.9 * c.Share(IsYesNo) : 0,
            nameof(ImportTarget.Payment) => PaymentScore(c),
            nameof(ImportTarget.Dussh) => DusshScore(c),
            _ => 0
        };
    }

    // 1 from `full` on, proportionally below it.
    private static double Spread(double unique, double full) => unique >= full ? 1 : unique / full;

    private static double NumberScore(Column c, Known k)
    {
        var share = c.Share(IsBib);
        if (share == 0)
            return 0;
        var score = share * (c.Unique >= 0.9 ? 1 : 0.4) * (c.Consecutive ? 1 : 0.85);
        // A column of years is a birth year; a gapless run of them may still be bibs (1990…2015), but less likely
        // than a run starting low, so a real bib column beside it wins.
        return c.Share(v => IsBirthYear(v, k.Year)) >= 0.8 ? score * (c.Consecutive ? 0.8 : 0.6) : score;
    }

    private static double BirthScore(Column c, Known k)
    {
        var dates = c.Share(v => CsvValues.TryDate(v, out var d) && IsBirthYear(d.Year, k.Year));
        var years = c.Share(v => IsBirthYear(v, k.Year));
        return Math.Max(dates, years * (c.Consecutive ? 0.5 : 0.95));
    }

    private static double ChipScore(Column c)
    {
        var values = c.Values.Where(v => v != "0").ToList();
        if (values.Count == 0)
            return 0;
        var share = values.Count(v => CsvValues.IsDigits(v) && SiCard.Identify(v) is not null) / (double)values.Count;
        // «0» = a runner without a chip: only a chip column has it. A column of exactly 5 digits and no «0» is FSOU codes.
        var hasZero = values.Count < c.Values.Count;
        var size = MedianLength(values) switch
        {
            >= 6 => 1,
            5 => hasZero ? 0.9 : AllFiveDigits(c) ? 0.3 : 0.6,
            _ => 0.3
        };
        // The «0»s repeat; uniqueness is judged on the real numbers.
        var unique = values.Distinct(StringComparer.Ordinal).Count() / (double)values.Count;
        return share * size * (unique >= 0.9 ? 1 : 0.6);
    }

    private static double FsouCodeScore(Column c)
    {
        // A «0» (no value) marks a chip column — codes never hold it.
        if (c.Values.Contains("0"))
            return 0;
        var share = c.Share(v => CsvValues.IsDigits(v) && v.Length is >= 3 and <= 6);
        if (share == 0)
            return 0;
        var leadingZero = c.Values.Any(v => v.Length > 1 && v[0] == '0' && CsvValues.IsDigits(v));
        var size = leadingZero || AllFiveDigits(c) ? 1 : MedianLength(c.Values) switch { 5 => 0.75, 4 or 6 => 0.55, _ => 0.35 };
        return share * size * (c.Unique >= 0.9 ? 1 : 0.3);
    }

    // Every value exactly five digits: the FSOU code's shape.
    private static bool AllFiveDigits(Column c) => c.Values.All(v => v.Length == 5 && CsvValues.IsDigits(v));

    // A sports school: «ДЮСШ», «СДЮСШОР», «КДЮСШ №3»… in at least half of the values.
    private static double DusshScore(Column c)
    {
        var share = c.Share(IsDussh);
        return share >= 0.5 ? 0.97 * share : 0;
    }

    private static bool IsDussh(string value) =>
        value.Contains("ДЮСШ", StringComparison.OrdinalIgnoreCase)
        || value.Contains("ДЮШС", StringComparison.OrdinalIgnoreCase)
        || value.Contains("СДЮШОР", StringComparison.OrdinalIgnoreCase)
        || value.Contains("DUSSH", StringComparison.OrdinalIgnoreCase);

    private static double PaymentScore(Column c)
    {
        var amounts = c.Values.Select(Amount).OfType<decimal>().ToList();
        if (amounts.Count == 0 || amounts.Max() < 10)
            return 0; // 0 / 1 flags are no money
        var share = amounts.Count / (double)c.Values.Count;
        var round = amounts.Count >= 2 && amounts.All(a => a % 10 == 0);
        return share * (round ? 0.9 : c.Unique <= 0.5 ? 0.8 : 0.5);
    }

    // A club is often all the file says besides names: repeating text, guessed only when nothing else fits.
    private static double RepeatedTextScore(Column c) =>
        c.Values.Count >= 4 && c.Unique <= 0.5 ? 0.55 * c.Share(v => v.Any(char.IsLetter) && !CsvValues.IsDate(v)) : 0;

    private static double FieldScore(Column c, ImportField field)
    {
        if (field.Field.IsSystem && field.Key == CustomField.SexKey)
            return 0.95 * c.Share(v => !CsvValues.IsDigits(v) && SexRules.Parse(field.Translate(v)) is not null);
        if (field.Field.Kind == CustomFieldKind.Choice && field.Field.Options.Count > 0)
            return 0.9 * c.Share(v => field.Field.MatchOption(field.Translate(v)) is not null);
        var name = (field.Field.Label + " " + field.Key).ToLowerInvariant();
        if (PhoneWords.Any(name.Contains))
            return 0.9 * c.Share(IsPhone);
        if (EmailWords.Any(name.Contains))
            return 0.95 * c.Share(IsEmail);
        return 0;
    }

    // With no column of whole names: the first two neighbouring columns of single capitalised words are the surname and
    // the first name; one such column of unique words alone is the surname.
    private static void AddNamePair(
        IReadOnlyList<Column> columns,
        IReadOnlyCollection<ImportTarget> open,
        Known k,
        List<(int Column, ImportTarget Target, double Score)> candidates)
    {
        var words = columns.Where(c => IsNameWordColumn(c, k)).ToList();
        for (var i = 0; i + 1 < words.Count; i++)
        {
            var (surname, first) = (words[i], words[i + 1]);
            if (first.Index != surname.Index + 1 || surname.Unique < 0.5 || first.Unique < 0.15)
                continue;
            candidates.Add((surname.Index, ImportTarget.FullName, NamePairScore));
            if (open.Contains(ImportTarget.FirstName))
                candidates.Add((first.Index, ImportTarget.FirstName, NamePairScore));
            return;
        }
        if (words.FirstOrDefault(c => c.Unique >= 0.7) is { } only)
            candidates.Add((only.Index, ImportTarget.FullName, MinScore));
    }

    private static bool IsNameWordColumn(Column c, Known k) =>
        c.Share(IsSingleName) >= 0.8
        && c.Share(IsPatronymic) < 0.5
        && c.Share(IsRank) < 0.5
        && c.Share(IsRegionName) < 0.5
        && c.Share(v => k.Groups.Contains(v) || k.Clubs.Contains(v) || k.Regions.Contains(v) || SexRules.Parse(v) is not null) < 0.5;

    // ── Value shapes ──

    private static bool IsNameWord(string word) =>
        char.IsLetter(word[0]) && char.IsUpper(word[0])
        && word.All(ch => char.IsLetter(ch) || ch is '\'' or '’' or 'ʼ' or '-')
        && word.Count(char.IsLetter) >= 2;

    private static bool IsFullName(string value) =>
        value.Split(' ', StringSplitOptions.RemoveEmptyEntries) is { Length: >= 2 and <= 4 } words && words.All(IsNameWord);

    private static bool IsSingleName(string value) => !value.Contains(' ') && IsNameWord(value);

    private static readonly string[] PatronymicEndings = ["ович", "евич", "йович", "івна", "ївна", "овна", "евна"];

    private static bool IsPatronymic(string value) =>
        PatronymicEndings.Any(e => value.EndsWith(e, StringComparison.OrdinalIgnoreCase));

    private static bool IsBib(string value) =>
        (CsvValues.IsDigits(value) && value.Length <= 4 && value.TrimStart('0').Length > 0)
        || (value.Contains('.') && RelayBib.TryParse(value, out var team, out var leg) && team > 0 && leg is not null);

    private static bool IsBirthYear(string value, int year) =>
        value.Length == 4 && CsvValues.IsDigits(value) && IsBirthYear(int.Parse(value, CultureInfo.InvariantCulture), year);

    // A runner is at least four; nobody born before 1920 runs.
    private static bool IsBirthYear(int birthYear, int year) => birthYear >= 1920 && birthYear <= year - 4;

    private static bool IsGroupName(string value) =>
        GroupName.Parse(value) is { Sex: not null } g && (g.Number is not null || g.Sex == GroupSex.Mixed);

    // Oblast adjectives («Київська», «Львівська обл.») and city names («м. Київ», «Одеса»).
    private static readonly string[] OblastStems =
    [
        "вінниц", "волин", "дніпропетров", "донец", "житомир", "закарпат", "запорі", "івано-франків", "київ",
        "кіровоград", "луган", "львів", "миколаїв", "одес", "полтав", "рівнен", "сум", "терноп", "харків", "херсон",
        "хмельниц", "черкас", "чернівец", "чернігів", "крим"
    ];

    private static readonly string[] Cities =
    [
        "київ", "львів", "харків", "одеса", "дніпро", "запоріжжя", "вінниця", "луцьк", "житомир", "ужгород",
        "івано-франківськ", "кропивницький", "луганськ", "миколаїв", "полтава", "рівне", "суми", "тернопіль", "херсон",
        "хмельницький", "черкаси", "чернівці", "чернігів", "донецьк", "сімферополь", "севастополь"
    ];

    private static bool IsRegionName(string value)
    {
        var text = value.ToLowerInvariant().Replace('’', '\'');
        var words = Regex.Split(text, @"[^\p{L}'-]+").Where(w => w.Length > 0).ToList();
        if (words.Count == 0 || words.Count > 4)
            return false;
        if (words.Any(w => Cities.Contains(w)) && (words.Count == 1 || text.StartsWith("м.", StringComparison.Ordinal)
                || words[0] is "м" or "місто"))
            return true;
        return words.Any(w => OblastStems.Any(s => w.StartsWith(s, StringComparison.Ordinal))
                              && (w.EndsWith("ська", StringComparison.Ordinal) || w.EndsWith("цька", StringComparison.Ordinal)
                                  || w.EndsWith("зька", StringComparison.Ordinal) || text.Contains("обл", StringComparison.Ordinal)));
    }

    private static readonly HashSet<string> Ranks =
    [
        .. new[]
        {
            "МСМК", "ЗМС", "МСУ", "МС", "КМСУ", "КМС", "I", "II", "III", "Iю", "IIю", "IIIю", "1ю", "2ю", "3ю", "Iюн",
            "IIюн", "IIIюн", "1юн", "2юн", "3юн", "юн", "б/р", "бр", "б/р ю", "б/р юн", "брю", "без розряду"
        }.Select(RankKey)
    ];

    private static string RankKey(string value) =>
        new(TextKey.Of(value).Where(ch => ch is not (' ' or '-' or '.' or '/')).ToArray());

    private static bool IsRank(string value) => Ranks.Contains(RankKey(value));

    private static readonly string[] YesNo = ["1", "0", "+", "-", "так", "ні", "т", "н", "yes", "no", "y", "n", "true", "false", "x", "✓"];

    private static bool IsYesNo(string value) => YesNo.Contains(value.ToLowerInvariant(), StringComparer.Ordinal);

    private static decimal? Amount(string value)
    {
        var text = value.ToLowerInvariant().Replace("грн", string.Empty).Replace("₴", string.Empty).Replace("uah", string.Empty)
            .Replace(" ", string.Empty).TrimEnd('.').Replace(',', '.');
        return decimal.TryParse(text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var amount)
               && amount < 100_000 ? amount : null;
    }

    private static readonly string[] PhoneWords = ["телефон", "тел.", "phone", "моб", "mobile", "tel"];
    private static readonly string[] EmailWords = ["mail", "пошт"];

    private static bool IsPhone(string value) =>
        value.All(ch => char.IsAsciiDigit(ch) || ch is '+' or ' ' or '-' or '(' or ')')
        && value.Count(char.IsAsciiDigit) is >= 9 and <= 13;

    private static bool IsEmail(string value) => EmailPattern.IsMatch(value);

    private static readonly Regex EmailPattern = new(@"^[^@\s]+@[^@\s]+\.[^@\s]+$", RegexOptions.Compiled);

    private static int MedianLength(IReadOnlyList<string> values) =>
        values.Count == 0 ? 0 : values.Select(v => v.Length).Order().ElementAt(values.Count / 2);

    // ── Inputs ──

    // The competition's names as TextKey sets, this year and the fields by key.
    private sealed class Known(ImportGuessContext context, int year, IReadOnlyList<ImportField> fields)
    {
        public HashSet<string> Groups { get; } = new(context.Groups, TextKey.Comparer);
        public HashSet<string> Clubs { get; } = new(context.Clubs, TextKey.Comparer);
        public HashSet<string> Regions { get; } = new(context.Regions, TextKey.Comparer);
        public int Year { get; } = year;
        public Dictionary<string, ImportField> Fields { get; } = fields.DistinctBy(f => f.Key).ToDictionary(f => f.Key);
    }

    // One column's non-blank values (a sample) and how they spread.
    private sealed class Column
    {
        private Column(int index, List<string> values)
        {
            Index = index;
            Values = values;
            Distinct = values.Distinct(TextKey.Comparer).Count();
            Unique = Distinct / (double)values.Count;
            var numbers = values.Where(v => CsvValues.IsDigits(v) && v.Length <= 9).Select(long.Parse).ToList();
            Consecutive = numbers.Count == values.Count && values.Count >= 3 && Unique >= 0.95
                          && numbers.Max() - numbers.Min() + 1 <= values.Count * 1.5 + 1;
        }

        public int Index { get; }
        public List<string> Values { get; }
        public int Distinct { get; }

        /// <summary>Distinct values / values: 1 when no value repeats.</summary>
        public double Unique { get; }

        /// <summary>Unique whole numbers with few gaps between the least and the greatest (bibs 1…30).</summary>
        public bool Consecutive { get; }

        public double Share(Func<string, bool> test) => Values.Count(test) / (double)Values.Count;

        // Null for a column with no value.
        public static Column? Of(IReadOnlyList<IReadOnlyList<string>> rows, int index)
        {
            var values = rows.Take(SampleRows)
                .Select(r => index < r.Count ? r[index].Trim() : string.Empty)
                .Where(v => v.Length > 0)
                .ToList();
            return values.Count == 0 ? null : new Column(index, values);
        }
    }
}
