using OrientPyx.BusinessLogic.Models;
using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// The UI names of the system fields («Стать», «№ команди», «ФСТ» — <see cref="CustomField.SystemFields"/>): the store gives them
/// their Ukrainian label, the screens show the current language's. A user / plugin field keeps its own label.
/// </summary>
internal static class SystemFieldLabels
{
    public static string LabelOf(CustomField field, ILocalizationService localization) => field.IsSystem
        ? field.Key switch
        {
            CustomField.SexKey => localization.Get("Participants.Col.Sex"),
            CustomField.TeamNumberKey => localization.Get("Participants.Col.ScoringTeamNumber"),
            CustomField.SportsSocietyKey => localization.Get("Participants.Col.SportsSociety"),
            _ => field.Label
        }
        : field.Label;

    /// <summary>The fields with the system ones renamed into the current language.</summary>
    public static IReadOnlyList<CustomField> Localized(IReadOnlyList<CustomField> fields, ILocalizationService localization) =>
        fields.Select(f => f.IsSystem ? f with { Label = LabelOf(f, localization) } : f).ToList();
}
