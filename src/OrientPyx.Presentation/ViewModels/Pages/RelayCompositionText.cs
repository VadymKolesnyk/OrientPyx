using System.Globalization;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>The «Склад» cell of «Команди»: what a relay team's composition check found, in the UI language.</summary>
public static class RelayCompositionText
{
    /// <summary>A rogaine team's broken rules («учасників 4, має бути 2–3; Іваненко — 15 р.»); blank when all is well.</summary>
    public static string Format(TeamComposition composition, ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(composition);
        ArgumentNullException.ThrowIfNull(localization);
        return string.Join("; ", composition.Issues.Select(i => string.Format(CultureInfo.CurrentCulture,
            localization.Get(i.Kind switch
            {
                TeamCompositionIssueKind.Size => "RelayTeams.Composition.Size",
                TeamCompositionIssueKind.NoWoman => "RelayTeams.Composition.NoWoman",
                TeamCompositionIssueKind.NoMan => "RelayTeams.Composition.NoMan",
                TeamCompositionIssueKind.HasMan => "RelayTeams.Composition.HasMan",
                TeamCompositionIssueKind.Under16 => "RelayTeams.Composition.Under16",
                TeamCompositionIssueKind.TooOld => "RelayTeams.Composition.TooOld",
                TeamCompositionIssueKind.TooYoung => "RelayTeams.Composition.TooYoung",
                _ => "RelayTeams.Composition.NoAdult"
            }), i.Member, i.Value, i.Limit)));
    }

    public static string Format(RelayComposition composition, ILocalizationService localization)
    {
        ArgumentNullException.ThrowIfNull(composition);
        ArgumentNullException.ThrowIfNull(localization);
        var parts = new List<string>(3);
        if (composition is { AgeSum: { } sum, MinAgeSum: { } min })
            parts.Add(string.Format(CultureInfo.CurrentCulture,
                localization.Get(sum < min ? "RelayTeams.Composition.AgeSumTooLow" : "RelayTeams.Composition.AgeSum"), sum, min));
        else if (composition.AgeSumUnknown)
            parts.Add(localization.Get("RelayTeams.Composition.AgeSumUnknown"));
        if (composition.NoWoman)
            parts.Add(localization.Get("RelayTeams.Composition.NoWoman"));
        if (composition.HasMan)
            parts.Add(localization.Get("RelayTeams.Composition.HasMan"));
        return string.Join("; ", parts);
    }
}
