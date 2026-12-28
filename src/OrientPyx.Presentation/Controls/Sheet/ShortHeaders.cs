using OrientPyx.Localization;

namespace OrientPyx.Presentation.Controls;

/// <summary>
/// The columns whose value is much narrower than their name («Поза конкурсом» over a checkbox): what their header draws
/// instead (<see cref="SheetColumn.ShortHeader"/>).
/// </summary>
internal static class ShortHeaders
{
    private static readonly Dictionary<string, string> Keys = new()
    {
        ["Participants.Col.Number"] = "Sheet.Short.Number",
        ["Participants.Col.StartTime"] = "Sheet.Short.StartTime",
        ["Participants.Col.OutOfCompetition"] = "Sheet.Short.OutOfCompetition",
        // The roster's blocks over the same values, once collapsed to one column.
        ["Participants.Roster.Block.StartTimes"] = "Sheet.Short.StartTime",
        ["Participants.Roster.Block.OutOfCompetition"] = "Sheet.Short.OutOfCompetition",
        ["FinishRead.Col.StartTime"] = "Sheet.Short.StartTime",
        ["FinishRead.Col.FinishTime"] = "Sheet.Short.FinishTime",
        // A time, a place and a gap are a few digits: the full names would double the columns.
        ["Participants.Col.Result"] = "Sheet.Short.Result",
        ["Participants.Col.Place"] = "Sheet.Short.Place",
        ["FinishRead.Col.ResultTime"] = "Sheet.Short.Result",
        ["FinishRead.Col.Place"] = "Sheet.Short.Place",
        ["FinishRead.Col.Gap"] = "Sheet.Short.Gap",
        ["RelayTeams.Col.Place"] = "Sheet.Short.Place",
    };

    /// <summary>The short caption for a header key, or null when the column shows its full name.</summary>
    public static string? For(string headerKey, ILocalizationService localization)
        => Keys.TryGetValue(headerKey, out var key) ? localization.Get(key) : null;
}
