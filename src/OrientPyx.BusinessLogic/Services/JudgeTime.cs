using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services;

/// <summary>
/// «Суддівський час» of a start sheet (Правила, Додаток 7): the starts counted from the judges' 00:00:00, which stands
/// for a time of day. Only the printed sheet is counted so; everything stored and judged stays in the calendar time.
/// </summary>
public static class JudgeTime
{
    /// <summary>The day's earliest start, down to the whole minute; null when nobody has a start.</summary>
    public static TimeSpan? Earliest(StartProtocolData data)
    {
        var starts = Starts(data).ToList();
        return starts.Count == 0 ? null : TimeSpan.FromMinutes(Math.Floor(starts.Min().TotalMinutes));
    }

    /// <summary>What 00:00:00 stands for on this sheet; null = the sheet is in the calendar time.</summary>
    public static TimeSpan? ZeroOf(StartProtocolSettings settings, StartProtocolData data) =>
        settings.UseJudgeTime ? settings.JudgeTimeZero ?? Earliest(data) : null;

    /// <summary>The first start before the sheet's 00:00:00 — such a sheet cannot be printed; null when all is well.</summary>
    public static TimeSpan? StartBeforeZero(StartProtocolSettings settings, StartProtocolData data)
    {
        if (ZeroOf(settings, data) is not { } zero)
            return null;
        var early = Starts(data).Where(t => t < zero).ToList();
        return early.Count == 0 ? null : early.Min();
    }

    /// <summary>The same data with every start counted from <paramref name="zero"/>.</summary>
    public static StartProtocolData Shift(StartProtocolData data, TimeSpan zero) => data with
    {
        Groups = data.Groups.Select(g => g with
        {
            Rows = g.Rows.Select(r => r with { StartTime = r.StartTime - zero }).ToList(),
            RelayTeams = g.RelayTeams?.Select(t => t with { StartTime = t.StartTime - zero }).ToList()
        }).ToList()
    };

    private static IEnumerable<TimeSpan> Starts(StartProtocolData data) =>
        data.Groups
            .SelectMany(g => g.Rows.Select(r => r.StartTime).Concat((g.RelayTeams ?? []).Select(t => t.StartTime)))
            .OfType<TimeSpan>();
}
