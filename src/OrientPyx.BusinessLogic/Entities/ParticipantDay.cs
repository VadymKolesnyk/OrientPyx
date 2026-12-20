using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Entities;

/// <summary>
/// A participant's per-day record. The mere existence of this row means "this participant runs on
/// this day"; deleting it removes the participant from the day only. Group and chip are optional
/// fields scoped to this day (a person may run a different group, or no group, on each day). The
/// chip is unique per day when non-blank (enforced in the service layer).
/// </summary>
public class ParticipantDay
{
    public Guid Id { get; set; } = Guid.NewGuid();

    /// <summary>Owning <see cref="EventDay"/> id (foreign key by convention; no navigation).</summary>
    public Guid EventDayId { get; set; }

    /// <summary>Owning <see cref="Participant"/> id (foreign key by convention; no navigation).</summary>
    public Guid ParticipantId { get; set; }

    /// <summary>Stable display/sort order within the day's grid.</summary>
    public int Order { get; set; }

    /// <summary>Group assignment for this day; null when not yet assigned (still a member of the day).</summary>
    public Guid? GroupId { get; set; }

    /// <summary>Chip number for this day; optional, free text. Unique per day when non-blank.</summary>
    public string Chip { get; set; } = string.Empty;

    /// <summary>
    /// This day's payment note (Оплата), used only while the competition is in per-day payment mode
    /// (<see cref="CompetitionInfo.PaymentPerDay"/>); free text like the competition-level
    /// <see cref="Participant.Payment"/>. Has its own writer so the debounced row save can't wipe it.
    /// </summary>
    public string Payment { get; set; } = string.Empty;

    /// <summary>
    /// Whether the participant is charged the raised (late) entry fee on THIS day, used only while the
    /// competition is in per-day payment mode (<see cref="CompetitionInfo.PaymentPerDay"/>); the
    /// competition-level flag lives on <see cref="Participant.PaysRaisedFee"/>. Both columns are kept, so
    /// toggling the mode never loses the flag (see <c>SetPaymentPerDayAsync</c>). Has its own writer so
    /// the debounced row save can't wipe it.
    /// </summary>
    public bool PaysRaisedFee { get; set; }

    /// <summary>Start time (time of day) for this day; null when not set. Per-day, member-only.</summary>
    public TimeSpan? StartTime { get; set; }

    /// <summary>
    /// The handicap start's lag behind the leader (a pursuit draw, «Гандикап»), in full precision — the assigned
    /// <see cref="StartTime"/> carries it cut to whole seconds. Null when the runner has no handicap (a plain draw,
    /// a mass start, no total to build it on). Written with the start time by every draw; a manual start change
    /// leaves it. Shown in the start protocol («Відставання»).
    /// </summary>
    public TimeSpan? HandicapGap { get; set; }

    /// <summary>Whether the participant runs out of competition (поза конкурсом) this day. Per-day, member-only.</summary>
    public bool OutOfCompetition { get; set; }

    /// <summary>
    /// Judge's manual correction added to the computed «Бали»; may be negative. Null means "not entered",
    /// which differs from 0: a rogaine team takes the smallest ENTERED bonus among its members, so an
    /// un-entered member must not drag the team to 0. Has its own writer (like
    /// <see cref="ResultStatusOverride"/>) so the debounced row save can't wipe it.
    /// </summary>
    public int? Bonus { get; set; }

    /// <summary>
    /// A judge's manual finish-status override for this participant on this day. When set, it wins over
    /// the status derived from the chip's read-out (so the participant tables show the manually-set
    /// OK/DNS/DSQ/… instead of the computed one); null leaves the status to automatic evaluation. Held
    /// here (per participant-day) rather than on a <c>FinishReadout</c> row so it stays stable when the
    /// chip is re-read and a newer read-out row appears.
    /// </summary>
    public FinishStatus? ResultStatusOverride { get; set; }

    /// <summary>The relay team this runner runs for on the day (Р-21); null outside a relay. On a relay day the
    /// runner's <see cref="GroupId"/> is kept equal to the team's group (Р-22).</summary>
    public Guid? TeamId { get; set; }

    /// <summary>The leg (1…<c>LegCount</c>) this runner runs in <see cref="TeamId"/>; null outside a relay — or on
    /// a team without a leg yet («без етапу»: an import brought more runners than the team has legs; the «Команди» page
    /// asks to fix it). Such a runner is evaluated alone and never placed, like a runner without a team (Р-22).</summary>
    public int? Leg { get; set; }

    public DateTimeOffset CreatedAt { get; set; } = DateTimeOffset.Now;
}
