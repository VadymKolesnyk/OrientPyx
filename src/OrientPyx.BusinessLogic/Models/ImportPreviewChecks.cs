namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// What the import preview points out before anything is written: groups the competition does not have (with the group
/// probably meant), rows repeating the same entry, a chip or a number two people would hold, and the athletes recognised by
/// name and birth year.
/// </summary>
public sealed record ImportPreviewChecks
{
    public static ImportPreviewChecks None { get; } = new();

    public IReadOnlyList<ImportNewGroup> NewGroups { get; init; } = [];

    /// <summary>The competition's groups, to pick one instead of a new group.</summary>
    public IReadOnlyList<string> ExistingGroups { get; init; } = [];

    /// <summary>Entries the file lists more than once: «Name (group)».</summary>
    public IReadOnlyList<string> RepeatedRows { get; init; } = [];

    public IReadOnlyList<ImportRepeat> RepeatedChips { get; init; } = [];

    public IReadOnlyList<ImportRepeat> RepeatedNumbers { get; init; } = [];

    /// <summary>The names of the athletes recognised by name and birth year.</summary>
    public IReadOnlyList<string> MatchedByName { get; init; } = [];

    public bool Any => NewGroups.Count + RepeatedRows.Count + RepeatedChips.Count + RepeatedNumbers.Count + MatchedByName.Count > 0;
}

/// <summary>A group the import would create: its name, how many rows are in it, and the existing group it looks like.</summary>
public sealed record ImportNewGroup(string Name, int Rows, string? Suggestion);

/// <summary>A chip (on one day) or a number that several people would hold.</summary>
public sealed record ImportRepeat(string Value, int? DayNumber, IReadOnlyList<string> Names);
