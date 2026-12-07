namespace OrientPyx.BusinessLogic.Services.SportIdent;

/// <summary>The SPORTident card families the station reader understands.</summary>
public enum SiCardKind
{
    Si5,
    Si6,
    Si8,
    Si9,
    Si10,
    Siac,
    Si11,
    PCard
}

/// <summary>
/// One time a card recorded: the station code, the seconds since midnight or midday (the card keeps a 12-hour
/// clock), and — on every card but the SI5 — the PM flag and the day of the week.
/// </summary>
public readonly record struct SiStamp(int Code, int Seconds, bool? Pm, DayOfWeek? Dow);

/// <summary>Everything read from one card at the read-out station.</summary>
public sealed class SiCardRead
{
    public required long CardNumber { get; init; }
    public required SiCardKind Kind { get; init; }

    /// <summary>When the card was read out (this computer's clock): the anchor every recorded time is dated by.</summary>
    public required DateTimeOffset ReadAt { get; init; }

    public SiStamp? Clear { get; init; }
    public SiStamp? Check { get; init; }
    public SiStamp? Start { get; init; }
    public SiStamp? Finish { get; init; }
    public IReadOnlyList<SiStamp> Punches { get; init; } = [];
}

/// <summary>
/// Where a card keeps what: which 128-byte blocks to read, where the punches start in those blocks joined
/// together, and how many punches fit. SI8 / SI9 / pCard hold everything in blocks 0–1; SI6 keeps its header in
/// block 0 and 32 punches in each of blocks 6–7; SI10 / SI11 / SIAC keep the header in block 0 and 32 punches in
/// each of blocks 4–7 (only the blocks the punch count needs are read).
/// </summary>
public sealed record SiCardLayout(int[] HeaderBlocks, int[] PunchBlocks, int PunchOffset, int MaxPunches)
{
    public const int BlockSize = 128;
    public const int PunchesPerBlock = BlockSize / 4;

    public static SiCardLayout For(SiCardKind kind) => kind switch
    {
        SiCardKind.Si6 => new([0], [6, 7], 128, 64),
        SiCardKind.Si8 => new([0, 1], [], 136, 30),
        SiCardKind.Si9 => new([0, 1], [], 56, 50),
        SiCardKind.PCard => new([0, 1], [], 176, 20),
        SiCardKind.Si10 or SiCardKind.Si11 or SiCardKind.Siac => new([0], [4, 5, 6, 7], 128, 128),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "An SI5 is read whole, not by blocks.")
    };

    /// <summary>The punch blocks to read for <paramref name="punchCount"/> punches.</summary>
    public int[] PunchBlocksFor(int punchCount)
    {
        if (PunchBlocks.Length == 0)
            return [];
        var needed = (Math.Min(punchCount, MaxPunches) + PunchesPerBlock - 1) / PunchesPerBlock;
        return PunchBlocks.Take(needed).ToArray();
    }
}
