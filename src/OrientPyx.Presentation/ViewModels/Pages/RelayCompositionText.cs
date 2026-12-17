using System.Globalization;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>The «Склад» cell of «Команди»: what a relay team's composition check found, in the UI language.</summary>
public static class RelayCompositionText
{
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
