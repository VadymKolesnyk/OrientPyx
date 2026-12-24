using OrientPyx.BusinessLogic.Enums;

namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// A read-only row in the finish-read log for the current day: the persisted read-out joined with the
/// participant who holds that chip on this day (when any).
/// </summary>
/// <param name="IsKnown">False when no participant on the day carries the chip (an unrecognised read);
/// the participant fields are then blank.</param>
/// <param name="Status">The derived finish status — only for a known participant on a discipline that
/// evaluates it, <see cref="FinishStatus.None"/> otherwise.</param>
/// <param name="StatusDetail">Short tooltip explanation (e.g. the first missing control), worded per
/// <paramref name="StatusDetailKind"/>.</param>
/// <param name="ResolvedStartTime">The effective start used for evaluation: the chip's own read-out
/// start, else the participant's assigned start paired with the finish's date.</param>
/// <param name="Elapsed">Finish − <paramref name="ResolvedStartTime"/>; null when no
/// participant/finish/start is known.</param>
/// <param name="Score">Collected «Бали» of this read-out (after the over-time penalty, before the «Бонус») for
/// point-scoring formats; null when the discipline scores none. See <see cref="Penalty"/> and <see cref="Bonus"/>.</param>
/// <param name="Place">1-based rank within the group on the day (rogaine by score then time, others by
/// time). Only assignable for an OK result; null for an unknown chip, a non-OK status or an
/// out-of-competition runner.</param>
/// <param name="Gap">Loss to the group leader (this runner's result time minus the group's place-1 time);
/// null for the leader themselves and for anyone without a place.</param>
/// <param name="CollectRentalChip">True when the chip is a rental one to collect now — the holder uses it
/// on no later day. Drives the chip cell's "collect the rental chip" highlight.</param>
/// <param name="IsManualStatus">True when <paramref name="Status"/> is a judge's override, not the
/// computed status. Drives the status cell's emphasis: bold, and bold-green when the override is
/// <see cref="FinishStatus.Ok"/>.</param>
public sealed record FinishReadoutRow(
    Guid Id,
    int Order,
    string ChipNumber,
    DateTimeOffset? StartTime,
    DateTimeOffset? FinishTime,
    bool IsKnown,
    string ParticipantNumber,
    string FullName,
    string GroupName,
    FinishStatus Status,
    string StatusDetail,
    DateTimeOffset? ResolvedStartTime,
    TimeSpan? Elapsed,
    int? Score = null,
    int? Place = null,
    TimeSpan? Gap = null,
    bool CollectRentalChip = false,
    bool IsManualStatus = false,
    FinishDetailKind StatusDetailKind = FinishDetailKind.MissingControl)
{
    /// <summary>
    /// The holder's own «Бонус» (judge's points correction) on a point-scoring row, or null when none is entered (or
    /// the row scores nothing). The row's total is <see cref="Score"/> + this.
    /// </summary>
    public int? Bonus { get; init; }

    /// <summary>
    /// The points the over-time penalty took off this read-out on a point-scoring row (0 = none; null when the row
    /// scores nothing). The points collected before it are <see cref="Score"/> + this.
    /// </summary>
    public int? Penalty { get; init; }

    /// <summary>How many fractional digits <see cref="Elapsed"/> and <see cref="Gap"/> are shown with — the result's
    /// <see cref="ParticipantDayResult.TimeDecimals"/> (0 unless the second ties with another place).</summary>
    public int TimeDecimals { get; init; }

    /// <summary>The log number («Id») of the chip's later read-out the shown <see cref="Place"/> comes from, when this
    /// row is not the chip's latest read-out (a re-read): the results count only the latest one. Null otherwise.</summary>
    public int? PlaceFromOrder { get; init; }

    /// <summary>What the group's «віднятий час на перегонах» took off this read-out — already left out of <see cref="Elapsed"/>;
    /// <see cref="NeutralDeduction.None"/> when nothing.</summary>
    public NeutralDeduction Neutral { get; init; } = NeutralDeduction.None;

    /// <summary>The day's «поправка часу станцій» entries that moved this read-out's times (already in the times shown); empty when none.</summary>
    public IReadOnlyList<ClockOffsetEntry> ClockOffsets { get; init; } = [];

    /// <summary>The finish is earlier than the start the run is timed from: no result and no place (in a relay — most
    /// likely the chips of two legs were swapped).</summary>
    public bool FinishBeforeStart { get; init; }

    /// <summary>Relay: a leg that finished before the previous one — the two chips a swap would exchange; null otherwise.</summary>
    public RelayChipSwap? ChipSwap { get; init; }

    /// <summary>Relay: the runner's team number; null outside a relay (then the relay fields below are unused).</summary>
    public int? RelayTeamNumber { get; init; }

    public string RelayTeamName { get; init; } = string.Empty;

    public int? RelayLeg { get; init; }

    /// <summary>Relay: the leg started from the group's restart (Р-29).</summary>
    public bool RelayRestarted { get; init; }

    /// <summary>Relay: the leg's named course («дистанція B», Р-44); null when none is named or determined.</summary>
    public string? RelayCourseCode { get; init; }
}

/// <summary>Two neighbouring legs of a relay team whose chips look swapped: the runner of leg <paramref name="Leg"/>
/// and the one of the leg before.</summary>
public sealed record RelayChipSwap(
    Guid DayId, int Leg, Guid ParticipantId, string FullName, string Chip,
    Guid PreviousParticipantId, string PreviousFullName, string PreviousChip);
