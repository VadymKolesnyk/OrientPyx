namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// «Здача чіпів»: the rental chips with their return mark and who had each one, day by day. One return covers all days.
/// <see cref="DayNumbers"/> lists the competition's days in order; <see cref="ChipReturnItem.Holders"/> is aligned with it.
/// </summary>
public sealed record ChipReturnList(IReadOnlyList<int> DayNumbers, IReadOnlyList<ChipReturnItem> Chips)
{
    public static ChipReturnList Empty { get; } = new([], []);
}

/// <summary>One rental chip on the return page. A holder reads «name · group · club»; empty when nobody had it that day.</summary>
public sealed record ChipReturnItem(
    Guid Id,
    string Number,
    string Note,
    DateTimeOffset? ReturnedAt,
    IReadOnlyList<string> Holders)
{
    /// <summary>Recorded on a participant on at least one day — such a chip is expected back.</summary>
    public bool IsIssued => Holders.Any(h => h.Length > 0);

    public bool IsReturned => ReturnedAt is not null;
}

/// <summary>What became of a chip read (or typed) on the return page.</summary>
public enum ChipReturnOutcome
{
    /// <summary>An issued chip, handed back now.</summary>
    Returned,

    /// <summary>Handed back before; its first time stays.</summary>
    AlreadyReturned,

    /// <summary>A chip of the base nobody holds: marked as present, not counted among the returned ones.</summary>
    NotIssued,

    /// <summary>Not in the rental base — somebody's own chip or a stranger's.</summary>
    NotRental
}

/// <summary>The outcome of one chip. For <see cref="ChipReturnOutcome.NotRental"/> <see cref="Chip"/> has an empty id and
/// only the holders (the owner, when a participant has this number).</summary>
public sealed record ChipReturnResult(ChipReturnOutcome Outcome, ChipReturnItem Chip, IReadOnlyList<int> DayNumbers);
