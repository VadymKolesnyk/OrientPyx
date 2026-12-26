using System.Globalization;

namespace OrientPyx.BusinessLogic.Services.Iof;

/// <summary>
/// The time of day of an IOF dateTime. It is the clock in the value's own offset (the export writes «day + clock @ the
/// day's offset»), so the computer's zone doesn't matter. Only «Z» (UTC — MeOS can export so) says nothing of the event's
/// zone: it becomes the local clock on that date, as MeOS reads it.
/// </summary>
public static class IofDateTimeText
{
    /// <summary>The clock of <paramref name="dateTime"/>, a «Z» one in the zone <paramref name="local"/>; null when it is
    /// not a dateTime.</summary>
    public static TimeSpan? Clock(string dateTime, TimeZoneInfo local)
    {
        if (!DateTimeOffset.TryParse(dateTime, CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
            return null;
        return dateTime.TrimEnd().EndsWith("Z", StringComparison.OrdinalIgnoreCase)
            ? TimeZoneInfo.ConvertTime(time, local).TimeOfDay
            : time.TimeOfDay;
    }
}
