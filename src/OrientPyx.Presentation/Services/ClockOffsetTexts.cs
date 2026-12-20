using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.Services;

/// <summary>The «поправка часу станцій» entries as text for tooltips, the splits panel, the edit modal and the log.</summary>
public static class ClockOffsetTexts
{
    /// <summary>«Старт +1:00:00, КП 45 +1:00:00»; blank when there are none.</summary>
    public static string Describe(IEnumerable<ClockOffsetEntry> entries, ILocalizationService localization) =>
        string.Join(", ", entries.Select(e => $"{Label(e, localization)} {ClockOffsets.FormatText(e.Offset)}"));

    /// <summary>The name of the station an entry is for: «Старт», «Фініш», «КП 45».</summary>
    public static string Label(ClockOffsetEntry entry, ILocalizationService localization) => entry.Kind switch
    {
        ClockOffsetKind.Start => localization.Get("ClockOffsets.Start"),
        ClockOffsetKind.Finish => localization.Get("ClockOffsets.Finish"),
        _ => string.Format(localization.Get("ClockOffsets.Control"), entry.Code)
    };

    /// <summary>The line of a tooltip / panel: «Час станцій виправлено: КП 45 +1:00:00»; null when none.</summary>
    public static string? Applied(IReadOnlyList<ClockOffsetEntry> entries, ILocalizationService localization) =>
        entries.Count == 0 ? null : string.Format(localization.Get("ClockOffsets.Applied"), Describe(entries, localization));
}
