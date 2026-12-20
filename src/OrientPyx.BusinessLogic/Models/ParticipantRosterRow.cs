namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// Aggregate ("Мандатка" / roster) model: one row per competition participant, with a
/// <see cref="RosterDayCell"/> for every day of the competition. Identity fields are the
/// competition-level participant values (shared across days); the per-day cells carry that day's
/// membership and group assignment.
/// </summary>
public sealed record ParticipantRosterRow(
    Guid ParticipantId,
    string FullName,
    string Number,
    string Rank,
    string Coach,
    DateTimeOffset? BirthDate,
    Guid? RegionId,
    string RegionName,
    Guid? ClubId,
    string ClubName,
    Guid? DusshId,
    string DusshName,
    string Representative,
    string FsouCode,
    bool IsFsouMember,
    string Payment,
    // Whether the competition charges the entry fee per day, so the roster knows whether «Оплата» is one
    // competition-level value or a per-day block.
    bool PaymentPerDay,
    string Note,
    bool PaysRaisedFee,
    IReadOnlyList<Guid> SelectedDiscountIds,
    decimal TotalEntryFee,
    IReadOnlyList<RosterDayCell> Days)
{
    /// <summary>The participant's additional-field values by field key (participant-level, Р-13). Read-only here;
    /// edits go through <c>ICompetitionEditorService.SetParticipantFieldAsync</c>.</summary>
    public IReadOnlyDictionary<string, string> Fields { get; init; } = new Dictionary<string, string>();

    /// <summary>«Мандатку пройдено» (competition-level, <see cref="Entities.Participant.CheckedIn"/>). Read-only
    /// here; toggled through <c>ICompetitionEditorService.SetParticipantsCheckedInAsync</c>, never by the row save.</summary>
    public bool CheckedIn { get; init; }
}

/// <summary>
/// One participant's standing on one day in the roster view. <see cref="IsMember"/> false (and a
/// null <see cref="LinkId"/>) means the participant does not run that day — the cell renders greyed.
/// Picking a group on a non-member cell creates the link (joins the day); clearing it removes the link.
/// <see cref="Chip"/> is that day's chip number (empty for a non-member).
/// </summary>
public sealed record RosterDayCell(
    Guid DayId,
    int DayNumber,
    Guid? LinkId,
    bool IsMember,
    Guid? GroupId,
    string GroupName,
    string Chip,
    // This day's own payment («Оплата» in per-day payment mode); empty for a non-member.
    string Payment,
    // Whether the raised (late) entry fee is charged for THIS day; only in force in per-day payment mode,
    // where the flag is per day rather than one for the whole entry. False for a non-member.
    bool PaysRaisedFee,
    TimeSpan? StartTime,
    bool OutOfCompetition,
    // The judge's points correction («бонус») for this day; null = none (empty for a non-member). Editable
    // on point-scoring days, already folded into Result.Score by ComputeDayResultsAsync.
    int? Bonus,
    // This day's computed run result (read-only except Status). Empty for a non-member or an unread chip.
    ParticipantDayResult Result)
{
    /// <summary>The day runs a relay (a relay group, or a team left from one): the roster's leg cells are live on it.</summary>
    public bool IsRelayDay { get; init; }

    /// <summary>The pursuit («Гандикап») lag behind the leader behind <see cref="StartTime"/>, full precision; null when the
    /// start is not a handicap start.</summary>
    public TimeSpan? HandicapGap { get; init; }

    /// <summary>The day has teams (a relay or rogaine group, or a team): the roster's «Команда» cells are live on it.</summary>
    public bool IsTeamDay { get; init; }

    /// <summary>The runner's team (relay or rogaine) and leg on the day, as stored (null when not on a team).</summary>
    public TeamPlacement? Relay { get; init; }
}
