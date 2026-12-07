using System.Globalization;

namespace OrientPyx.BusinessLogic.Services.SportIdent;

/// <summary>
/// Writes a card read straight from the station as one data row of the SPORTident Reader «Config+ (card readout)»
/// list — the layout under <see cref="SportIdentCsvReadoutParser.ConfigPlusHeader"/> — so the station feeds the same
/// read-out file, and the same parser, as SPORTident Reader does.
/// </summary>
public static class SportIdentConfigPlusRowWriter
{
    // Column positions in ConfigPlusHeader (45 fixed columns; the punch triplets follow «No. of records»).
    private const int FixedColumns = 45;
    private const int NoColumn = 0;
    private const int ReadOnColumn = 1;
    private const int SiidColumn = 2;
    private const int ClearColumn = 4;
    private const int CheckColumn = 10;
    private const int StartColumn = 13;
    private const int FinishColumn = 19;
    private const int RecordCountColumn = 44;

    private static readonly TimeSpan HalfDay = TimeSpan.FromHours(12);

    /// <summary>The row for <paramref name="card"/>, numbered <paramref name="number"/>, ending in «;» and a line break.</summary>
    public static string Row(SiCardRead card, int number)
    {
        var fields = new string[FixedColumns];
        Array.Fill(fields, string.Empty);
        fields[NoColumn] = number.ToString(CultureInfo.InvariantCulture);
        fields[ReadOnColumn] = card.ReadAt.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
        fields[SiidColumn] = card.CardNumber.ToString(CultureInfo.InvariantCulture);
        Put(fields, ClearColumn, card.Clear, card.ReadAt);
        Put(fields, CheckColumn, card.Check, card.ReadAt);
        Put(fields, StartColumn, card.Start, card.ReadAt);
        Put(fields, FinishColumn, card.Finish, card.ReadAt);
        fields[RecordCountColumn] = card.Punches.Count.ToString(CultureInfo.InvariantCulture);

        var row = new List<string>(fields);
        foreach (var punch in card.Punches)
        {
            var (time, dow) = TimeOfDay(punch, card.ReadAt);
            row.Add(punch.Code.ToString(CultureInfo.InvariantCulture));
            row.Add(dow);
            row.Add(time);
        }

        return string.Join(';', row) + ";\r\n";
    }

    private static void Put(string[] fields, int column, SiStamp? stamp, DateTimeOffset readAt)
    {
        if (stamp is not { } s)
            return;
        var (time, dow) = TimeOfDay(s, readAt);
        fields[column] = s.Code > 0 ? s.Code.ToString(CultureInfo.InvariantCulture) : string.Empty;
        fields[column + 1] = dow;
        fields[column + 2] = time;
    }

    /// <summary>
    /// A recorded time as a 24-hour time of day and the two-letter weekday. A card with the PM flag and weekday
    /// (SI6 and newer) gives both directly. An SI5 records neither, so its time is taken as the latest moment
    /// with that 12-hour reading at or before the read-out — the course was run before the card was read.
    /// </summary>
    public static (string Time, string Dow) TimeOfDay(SiStamp stamp, DateTimeOffset readAt)
    {
        var seconds = TimeSpan.FromSeconds(stamp.Seconds);
        if (stamp.Pm is { } pm)
            return (Format(pm ? seconds + HalfDay : seconds), stamp.Dow is { } d ? DowCode(d) : string.Empty);

        var day = readAt.Date;
        DateTime? best = null;
        foreach (var candidate in new[] { day + seconds + HalfDay, day + seconds, day.AddDays(-1) + seconds + HalfDay })
        {
            if (candidate <= readAt.DateTime && (best is null || candidate > best))
                best = candidate;
        }
        var resolved = best ?? day.AddDays(-1) + seconds;
        return (Format(resolved.TimeOfDay), DowCode(resolved.DayOfWeek));
    }

    private static string Format(TimeSpan time) =>
        new TimeSpan(time.Hours, time.Minutes, time.Seconds).ToString(@"hh\:mm\:ss", CultureInfo.InvariantCulture);

    private static string DowCode(DayOfWeek dow) => dow switch
    {
        DayOfWeek.Monday => "Mo",
        DayOfWeek.Tuesday => "Tu",
        DayOfWeek.Wednesday => "We",
        DayOfWeek.Thursday => "Th",
        DayOfWeek.Friday => "Fr",
        DayOfWeek.Saturday => "Sa",
        _ => "Su"
    };
}
