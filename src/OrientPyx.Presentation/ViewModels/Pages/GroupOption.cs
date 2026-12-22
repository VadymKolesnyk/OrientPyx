using OrientPyx.Localization;

namespace OrientPyx.Presentation.ViewModels.Pages;

/// <summary>
/// A selectable group for a participant's per-day group cell: a group id paired with its display
/// name. A null <see cref="Id"/> is the "(none)" sentinel meaning the participant has no group
/// assigned that day (but is still a member of the day).
/// </summary>
public sealed class GroupOption
{
    private readonly ILocalizationService _localization;

    public GroupOption(Guid? id, string name, ILocalizationService localization,
        int? minBirthYear = null, int? maxBirthYear = null, int controlCount = 0, bool isRelay = false,
        BusinessLogic.Models.AgeOnDayRule? ageOnDay = null)
    {
        Id = id;
        _name = name;
        _localization = localization;
        MinBirthYear = minBirthYear;
        MaxBirthYear = maxBirthYear;
        ControlCount = controlCount;
        IsRelay = isRelay;
        AgeOnDay = ageOnDay;
        Sex = id is null ? null : BusinessLogic.Models.GroupName.Parse(name).Sex;
    }

    /// <summary>Who runs in the group by its name («Ж14» → women, «МІКС12» → mixed); null for the sentinel or a name
    /// that says nothing. Drives the red «Стать» cell of a man in a women's group (<see cref="SexViolationReason"/>)
    /// and the sex a blank one gets.</summary>
    public BusinessLogic.Models.GroupSex? Sex { get; }

    /// <summary>A rogaine group's age window by the age on the day of the start; null = the birth-year window.</summary>
    public BusinessLogic.Models.AgeOnDayRule? AgeOnDay { get; }

    /// <summary>The group runs a relay on the day — a team runner's whole team may be moved into it.</summary>
    public bool IsRelay { get; }

    /// <summary>
    /// The most control punches a member of this group may make on the day (<see cref="ChipCapacity.NeededPunches"/>);
    /// 0 when the group has no course yet. A chip whose model holds fewer punches is flagged on the chip cell.
    /// </summary>
    public int ControlCount { get; }

    /// <summary>
    /// A localized explanation that <paramref name="chip"/> is a SportIdent card too small for this group's course
    /// (names the model, its capacity, the group and its control count), or an empty string when the chip fits,
    /// is unknown or blank, or the group has no course. Used as the chip cell's tooltip.
    /// </summary>
    public string ChipCapacityReason(string? chip)
    {
        if (SiCard.TooSmall(chip, ControlCount) is not { } card)
            return string.Empty;
        return string.Format(_localization.Get("Participants.ChipCapacity.TooSmall"),
            (chip ?? string.Empty).Trim(), card.Model, card.Capacity, Label, ControlCount);
    }

    private readonly string _name;

    /// <summary>Group id, or null for the "(none)" sentinel.</summary>
    public Guid? Id { get; }

    /// <summary>Earliest allowed birth year, inclusive ("не старше"); null = no lower bound.</summary>
    public int? MinBirthYear { get; }

    /// <summary>Latest allowed birth year, inclusive ("не молодше"); null = no upper bound.</summary>
    public int? MaxBirthYear { get; }

    /// <summary>Display name; the localized "(none)" placeholder for the sentinel.</summary>
    public string Label => Id is null ? _localization.Get("Participants.Group.None") : _name;

    /// <summary>
    /// A localized explanation that a participant whose «Стать» is <paramref name="sex"/> may not run in this group —
    /// a man in a women's group (Правила, розд. VII п. 1, пп. 3) — or an empty string when they may (a woman in a men's
    /// group, a mixed group, an unknown sex). Used as the «Стать» cell's tooltip.
    /// </summary>
    public string SexViolationReason(string? sex) =>
        BusinessLogic.Models.SexRules.Violates(BusinessLogic.Models.SexRules.Parse(sex), Sex)
            ? string.Format(_localization.Get("Participants.SexViolation"), Label)
            : string.Empty;

    /// <summary>
    /// Whether a participant born on <paramref name="birthDate"/> falls outside this group's age window — the birth year's,
    /// or for a rogaine group the age on the day of the start. False when the date is unset or nothing bounds it.
    /// </summary>
    public bool ViolatesAge(DateTimeOffset? birthDate) => AgeOnDay is { } rule
        ? rule.Check(birthDate) is not null
        : BusinessLogic.Entities.Group.ViolatesAgeWindow(birthDate?.Year, MinBirthYear, MaxBirthYear);

    /// <summary>
    /// A localized explanation of why a participant born on <paramref name="birthDate"/> falls outside this
    /// group's age window — naming the group and the breached bound — or an empty string when there is no
    /// violation (date/group unset, or within the window). Used as the birth-date cell's tooltip.
    /// </summary>
    public string AgeViolationReason(DateTimeOffset? birthDate)
    {
        if (AgeOnDay is { } rule)
            return rule.Check(birthDate) is { } breach
                ? string.Format(_localization.Get(breach.TooOld ? "Participants.AgeOnDay.TooOld" : "Participants.AgeOnDay.TooYoung"),
                    Label, breach.Bound, breach.Age)
                : string.Empty;
        if (BusinessLogic.Entities.Group.CheckAgeWindow(birthDate?.Year, MinBirthYear, MaxBirthYear) is not { } violation)
            return string.Empty;
        return string.Format(_localization.Get(violation.TooOld
                ? "Participants.AgeViolation.TooOld"
                : "Participants.AgeViolation.TooYoung"),
            Label, violation.BoundYear);
    }
}
