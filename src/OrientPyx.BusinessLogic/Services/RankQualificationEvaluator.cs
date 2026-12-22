using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// Evaluates the awarded sports rank («виконаний розряд», Додаток 90 до Кваліфікаційних норм ЄСКУ, спортивне
/// орієнтування) for a single result, against the editable application-level qualification table. Pure logic (no
/// I/O): the caller loads the table rows and supplies the already-computed course rank, the group's level, whether the
/// discipline is point-scoring, and the runner's and the group leader's results as whole numbers — a time in whole
/// seconds (as the protocol shows it), a score in points. A rank's norm is the leader's result × the cell's % rounded
/// in the runner's favour (умови, п. 5): a time norm up to the whole second, a score norm down to the whole point. The
/// same <see cref="Norm"/> prints the protocol's derivation line, so the printed norms and the awards always agree.
/// </summary>
public static class RankQualificationEvaluator
{
    // Canonical rank names (must match the seeded SportRank names). КМС is "КМСУ", master is "МСУ".
    public const string Master = "МСУ";
    public const string Kms = "КМСУ";
    public const string First = "I";
    public const string Second = "II";
    public const string Third = "III";
    public const string FirstJunior = "I-ю";
    public const string SecondJunior = "II-ю";
    public const string ThirdJunior = "III-ю";

    /// <summary>«Без розряду (дорослі)» — the rank list entry a blank rank of an adult group counts as.</summary>
    public const string NoRank = "б/р";

    /// <summary>«Без розряду (юнаки)» — the rank list entry a blank rank of a junior group counts as.</summary>
    public const string NoRankJunior = "б/р ю";

    // From the highest down.
    private static readonly string[] Highest = [Master, Kms, First, Second, Third, FirstJunior, SecondJunior, ThirdJunior];

    /// <summary>The higher of two awarded ranks (a runner placed in several rankings gets the best); null = none.</summary>
    public static string? Higher(string? a, string? b)
    {
        static int Order(string? rank) => rank is not null && Array.IndexOf(Highest, rank) is var i and >= 0 ? i : int.MaxValue;
        return a is null ? b : b is null || Order(a) <= Order(b) ? a : b;
    }

    /// <summary>The oldest «юнак» (Ч/Ж 12–18, by birth year): such a runner of an adult group who misses «III» may still
    /// earn «III-ю».</summary>
    public const int JuniorMaxAge = 18;

    /// <summary>The youngest age category of Додаток 90 (Ч/Ж 12): the law gives a younger group no ranks.</summary>
    public const int MinRankAge = 12;

    /// <summary>
    /// The awarded rank for a result, or null when none qualifies. <paramref name="rank"/> is the computed course rank;
    /// the row with the largest <see cref="RankQualificationRow.Rank"/> ≤ it applies, and the highest rank whose
    /// <see cref="Norm"/> the result meets is returned. <paramref name="result"/> and <paramref name="leaderResult"/>
    /// are whole seconds for a time discipline (no slower than the norm qualifies), points for a point-scoring one (no
    /// fewer than the norm qualifies). Junior groups never offer КМС/I and remap the lower three columns to I-ю / II-ю /
    /// III-ю; in an adult group <paramref name="junior"/> (a runner of at most <see cref="JuniorMaxAge"/>) adds «III-ю»
    /// after «III».
    /// </summary>
    public static string? Award(
        IReadOnlyList<RankQualificationRow> rows,
        int rank,
        GroupRankLevel level,
        bool pointsBased,
        int result,
        int leaderResult,
        bool junior = false)
    {
        if (leaderResult <= 0 || ApplicableRow(rows, rank, level) is not { } row)
            return null;

        foreach (var (name, percent) in AttainableRanks(row, level, pointsBased, junior))
        {
            var norm = Norm(leaderResult, percent, pointsBased);
            if (pointsBased ? result >= norm : result <= norm)
                return name;
        }

        return null;
    }

    /// <summary>
    /// A rank's norm: <paramref name="percent"/> % of the leader's result, rounded in the runner's favour (Додаток 90,
    /// умови п. 5) — a time (whole seconds) up to the whole second, a score down to the whole point.
    /// </summary>
    public static int Norm(int leaderResult, int percent, bool pointsBased)
    {
        var scaled = (long)leaderResult * percent;
        return (int)(pointsBased ? scaled / 100 : (scaled + 99) / 100);
    }

    /// <summary>A runner born in <paramref name="birthYear"/> is a «юнак» in <paramref name="year"/> (age by birth year,
    /// at most <see cref="JuniorMaxAge"/>); false when the birth year is unknown.</summary>
    public static bool IsJunior(int? birthYear, int year) =>
        birthYear is { } born && year - born <= JuniorMaxAge;

    /// <summary>
    /// The applicable qualification row for a computed course <paramref name="rank"/> (the largest threshold
    /// ≤ it), or null when none applies / the level offers no ranks. Exposed so the protocol can show the
    /// derivation (course class + per-rank norms) using the same bracket the award uses.
    /// </summary>
    public static RankQualificationRow? ApplicableRow(IReadOnlyList<RankQualificationRow> rows, int rank, GroupRankLevel level)
    {
        if (level == GroupRankLevel.None || rows.Count == 0)
            return null;
        RankQualificationRow? row = null;
        foreach (var r in rows)
            if (r.Rank <= rank && (row is null || r.Rank > row.Rank))
                row = r;
        return row;
    }

    /// <summary>
    /// The attainable (rank name, threshold %) pairs for a bracket row, highest rank first, with the
    /// non-attainable cells (null) dropped — the percentage is a max % of the leader's time for a time
    /// discipline, a min % of the leader's score for a point-scoring one. <paramref name="junior"/> adds «III-ю» to an
    /// adult group's list. Used both to award a rank and to print the derivation line, so the two stay in lock-step.
    /// </summary>
    public static IReadOnlyList<(string Name, int Percent)> AttainableRanks(
        RankQualificationRow row, GroupRankLevel level, bool pointsBased, bool junior = false) =>
        Candidates(row, level, pointsBased, junior)
            .Where(c => c.Cell is not null)
            .Select(c => (c.Name, c.Cell!.Value))
            .ToList();

    private static IEnumerable<(int? Cell, string Name)> Candidates(
        RankQualificationRow row, GroupRankLevel level, bool pointsBased, bool junior)
    {
        if (level == GroupRankLevel.Junior)
        {
            // Adult ranks need a distance for 16 and older (Додаток 90, умови п. 6); the shared columns
            // «другий розряд, перший юнацький», «третій розряд, другий юнацький» and «третій юнацький» give the
            // junior ranks.
            yield return (pointsBased ? row.PointsSecond : row.TimeSecond, FirstJunior);
            yield return (pointsBased ? row.PointsThird : row.TimeThird, SecondJunior);
            yield return (pointsBased ? row.PointsThirdJunior : row.TimeThirdJunior, ThirdJunior);
            yield break;
        }

        yield return (pointsBased ? row.PointsKms : row.TimeKms, Kms);
        yield return (pointsBased ? row.PointsFirst : row.TimeFirst, First);
        yield return (pointsBased ? row.PointsSecond : row.TimeSecond, Second);
        yield return (pointsBased ? row.PointsThird : row.TimeThird, Third);
        // A «юнак» on an adult distance who misses «III» may still meet the «третій юнацький» column.
        if (junior)
            yield return (pointsBased ? row.PointsThirdJunior : row.TimeThirdJunior, ThirdJunior);
    }
}
