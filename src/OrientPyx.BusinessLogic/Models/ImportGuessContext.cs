namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// What the competition already has, for guessing a CSV / Excel column from its values: a column whose values are
/// mostly the competition's group / club / region names (compared via <see cref="TextKey"/>) is that column.
/// </summary>
public sealed record ImportGuessContext(
    IReadOnlyCollection<string> Groups,
    IReadOnlyCollection<string> Clubs,
    IReadOnlyCollection<string> Regions)
{
    /// <summary>A competition with nothing yet: only the shapes of the values count.</summary>
    public static ImportGuessContext Empty { get; } = new([], [], []);
}
