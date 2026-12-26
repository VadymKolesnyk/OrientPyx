namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// What <c>IIofExportService</c> builds: the list (results with splits or the start list), the days in it and the
/// options a caller may set itself. A missing option takes the competition's saved IOF settings
/// (<see cref="IofExportSettings"/>, the ones «Експорт IOF XML» keeps). The texts that depend on the window's language
/// come in the request — BusinessLogic has no localization of its own.
/// </summary>
/// <param name="Kind">The list to write.</param>
/// <param name="DayIds">The exported days; one for a single-day file, several for Event/Race + <c>raceNumber</c>.</param>
/// <param name="DayLabel">The localized «День» — in the event name of one day of several («Кубок — День 2») and in the
/// race names.</param>
public sealed record IofExportRequest(IofListKind Kind, IReadOnlyList<Guid> DayIds, string DayLabel)
{
    /// <summary>The groups written, by name (case- and homoglyph-insensitive); null = every group of the days.</summary>
    public IReadOnlySet<string>? Groups { get; init; }

    /// <summary>The runner's organisation; null = the saved setting.</summary>
    public IofOrganisationSource? Organisation { get; init; }

    /// <summary>Whether birth dates are written; null = the saved setting.</summary>
    public bool? IncludeBirthDates { get; init; }

    /// <summary>Results: relay legs as persons of a class per leg (RouteGadget); null = the saved setting.</summary>
    public bool? RelayLegsAsPersons { get; init; }

    /// <summary>The localized «етап» of the per-leg class names («Ч21 — етап 2»); null = «етап».</summary>
    public string? LegLabel { get; init; }

    /// <summary>The additional data (<see cref="IofExtensions"/>); null = the saved setting.</summary>
    public bool? Extensions { get; init; }

    /// <summary>The additional data left out (<see cref="IofExportSettings.HiddenFields"/>); null = the saved setting.</summary>
    public IReadOnlySet<string>? HiddenFields { get; init; }

    /// <summary>The localized name of the entry fee; null = «Стартовий внесок».</summary>
    public string? FeeLabel { get; init; }

    /// <summary>A localization key → its text (plugin column labels); null = no labels.</summary>
    public Func<string, string>? Text { get; init; }
}
