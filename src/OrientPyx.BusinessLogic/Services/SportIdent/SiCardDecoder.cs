namespace OrientPyx.BusinessLogic.Services.SportIdent;

/// <summary>
/// Turns card memory, as the read-out station returns it, into a <see cref="SiCardRead"/>. Pure byte decoding:
/// the station dialogue that fetches the blocks is <see cref="SportIdentStationReader"/>.
/// </summary>
public static class SiCardDecoder
{
    private const int NoTime = 0xEEEE;

    /// <summary>
    /// The family of a card announced by an «SI8 and newer inserted» event, from its number range. Null for a
    /// family the reader does not decode (tCard, fCard).
    /// </summary>
    public static SiCardKind? KindOfNewCard(long number) => number switch
    {
        >= 1_000_000 and <= 1_999_999 => SiCardKind.Si9,
        >= 2_000_000 and <= 2_999_999 => SiCardKind.Si8,
        >= 4_000_000 and <= 4_999_999 => SiCardKind.PCard,
        >= 7_000_000 and <= 7_999_999 => SiCardKind.Si10,
        >= 8_000_000 and <= 8_999_999 => SiCardKind.Siac,
        >= 9_000_000 and <= 9_999_999 => SiCardKind.Si11,
        _ => null
    };

    /// <summary>The card number in an insert event's data: station code (2 bytes), then 4 card bytes.</summary>
    public static long NumberInDetectEvent(byte command, ReadOnlySpan<byte> data)
    {
        if (data.Length < 6)
            return 0;
        if (command == SiProtocol.Si5Detected)
            return Si5Number(data[3], data[4], data[5]);
        // The top byte is the card series; the number is the lower three.
        return (data[3] << 16) | (data[4] << 8) | data[5];
    }

    /// <summary>
    /// An SI5 from its 128 bytes of memory. Punches 1–30 sit in five 3-byte records per 16-byte row, after the row's
    /// first byte (which holds punches 31–36 with no time, not read here); the punch count byte holds count + 1.
    /// </summary>
    public static SiCardRead DecodeSi5(ReadOnlySpan<byte> data, DateTimeOffset readAt)
    {
        RequireLength(data, SiCardLayout.BlockSize);

        var count = Math.Clamp(data[23] - 1, 0, 30);
        var punches = new List<SiStamp>(count);
        for (var offset = 32; punches.Count < count && offset + 3 <= data.Length; offset += 3)
        {
            if (offset % 16 == 0)
                offset++;
            var seconds = (data[offset + 1] << 8) | data[offset + 2];
            if (seconds != NoTime)
                punches.Add(new SiStamp(data[offset], seconds, null, null));
        }

        return new SiCardRead
        {
            CardNumber = Si5Number(data[6], data[4], data[5]),
            Kind = SiCardKind.Si5,
            ReadAt = readAt,
            Start = Si5Time(data, 19),
            Finish = Si5Time(data, 21),
            Check = Si5Time(data, 25),
            Punches = punches
        };
    }

    /// <summary>
    /// Any card but the SI5, from its blocks joined in the order <see cref="SiCardLayout"/> reads them (header
    /// blocks, then punch blocks).
    /// </summary>
    public static SiCardRead Decode(SiCardKind kind, ReadOnlySpan<byte> data, DateTimeOffset readAt)
    {
        if (kind == SiCardKind.Si5)
            return DecodeSi5(data, readAt);
        RequireLength(data, SiCardLayout.BlockSize);

        var layout = SiCardLayout.For(kind);
        var count = Math.Min(PunchCount(kind, data), layout.MaxPunches);
        var punches = new List<SiStamp>(count);
        for (var i = 0; i < count; i++)
        {
            var offset = layout.PunchOffset + i * 4;
            if (offset + 4 > data.Length)
                break;
            if (Record(data, offset) is { } stamp)
                punches.Add(stamp);
        }

        if (kind == SiCardKind.Si6)
        {
            return new SiCardRead
            {
                CardNumber = (data[11] << 16) | (data[12] << 8) | data[13],
                Kind = kind,
                ReadAt = readAt,
                Finish = Record(data, 20),
                Start = Record(data, 24),
                Check = Record(data, 28),
                Clear = Record(data, 32),
                Punches = punches
            };
        }

        return new SiCardRead
        {
            CardNumber = (data[25] << 16) | (data[26] << 8) | data[27],
            Kind = kind,
            ReadAt = readAt,
            Check = Record(data, 8),
            Start = Record(data, 12),
            Finish = Record(data, 16),
            Punches = punches
        };
    }

    /// <summary>The punch count in a card's block 0 (every card but the SI5).</summary>
    public static int PunchCount(SiCardKind kind, ReadOnlySpan<byte> block0) =>
        kind == SiCardKind.Si6 ? block0[18] : block0[22];

    // A 4-byte record: TD byte (bit 0 = PM, bits 1–3 = weekday from Sunday, bits 6–7 = station code high bits),
    // station code, then the 12-hour seconds. 0xEEEE = nothing recorded.
    private static SiStamp? Record(ReadOnlySpan<byte> data, int offset)
    {
        var seconds = (data[offset + 2] << 8) | data[offset + 3];
        if (seconds == NoTime)
            return null;
        var td = data[offset];
        var code = ((td >> 6) << 8) | data[offset + 1];
        var dayBits = (td >> 1) & 0x07;
        DayOfWeek? dow = dayBits <= 6 ? (DayOfWeek)dayBits : null;
        return new SiStamp(code, seconds, (td & 1) == 1, dow);
    }

    private static SiStamp? Si5Time(ReadOnlySpan<byte> data, int offset)
    {
        var seconds = (data[offset] << 8) | data[offset + 1];
        return seconds == NoTime ? null : new SiStamp(0, seconds, null, null);
    }

    // SI5 numbers: the series byte times 100 000 plus the 16-bit number (series 0 and 1 print the bare number).
    private static long Si5Number(byte series, byte high, byte low)
    {
        var number = (high << 8) | low;
        return series < 2 ? number : series * 100_000L + number;
    }

    private static void RequireLength(ReadOnlySpan<byte> data, int length)
    {
        if (data.Length < length)
            throw new ArgumentException($"Card data is {data.Length} bytes, at least {length} expected.", nameof(data));
    }
}
