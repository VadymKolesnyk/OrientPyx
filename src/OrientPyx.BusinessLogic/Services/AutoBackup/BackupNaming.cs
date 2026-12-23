using System.Globalization;
using System.Text.RegularExpressions;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.AutoBackup;

/// <summary>
/// The file names of the backups: «&lt;identifier&gt; yyyy-MM-dd HH-mm-ss.opyx», with a mark for the permanent copies
/// («… [день 2 закрито].opyx», «… [вихід].opyx», «… [вручну].opyx», «… [перед очищенням].opyx»). The name is the only record of a copy's time and kind.
/// </summary>
public static class BackupNaming
{
    public const string Extension = ".opyx";
    private const string TimeFormat = "yyyy-MM-dd HH-mm-ss";
    private const string ExitMark = "вихід";
    private const string ManualMark = "вручну";
    private const string BeforeClearMark = "перед очищенням";

    private static readonly Regex NamePattern = new(
        @"^(?<id>.+) (?<time>\d{4}-\d{2}-\d{2} \d{2}-\d{2}-\d{2})(?: \[(?<mark>[^\]]+)\])?\.opyx$",
        RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static readonly Regex DayMark = new(@"^день (?<n>\d+) закрито$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static string FileName(string identifier, DateTime time, BackupKind kind, int? dayNumber = null)
    {
        var mark = kind switch
        {
            BackupKind.DayClosed => $" [день {dayNumber ?? 0} закрито]",
            BackupKind.Exit => $" [{ExitMark}]",
            BackupKind.Manual => $" [{ManualMark}]",
            BackupKind.BeforeClear => $" [{BeforeClearMark}]",
            _ => string.Empty,
        };
        return $"{identifier} {time.ToString(TimeFormat, CultureInfo.InvariantCulture)}{mark}{Extension}";
    }

    /// <summary>Reads a backup's name; false for any other file (the half-written «.new-…» files included).</summary>
    public static bool TryParse(string fileName, string identifier, out DateTime time, out BackupKind kind, out int? dayNumber)
    {
        time = default;
        kind = BackupKind.Regular;
        dayNumber = null;
        var match = NamePattern.Match(fileName);
        if (!match.Success || !string.Equals(match.Groups["id"].Value, identifier, StringComparison.OrdinalIgnoreCase))
            return false;
        if (!DateTime.TryParseExact(match.Groups["time"].Value, TimeFormat, CultureInfo.InvariantCulture, DateTimeStyles.None, out time))
            return false;

        var mark = match.Groups["mark"];
        if (!mark.Success)
            return true;
        if (mark.Value == ExitMark)
            kind = BackupKind.Exit;
        else if (mark.Value == ManualMark)
            kind = BackupKind.Manual;
        else if (mark.Value == BeforeClearMark)
            kind = BackupKind.BeforeClear;
        else if (DayMark.Match(mark.Value) is { Success: true } day)
        {
            kind = BackupKind.DayClosed;
            dayNumber = int.Parse(day.Groups["n"].Value, CultureInfo.InvariantCulture);
        }
        else
            return false; // an unknown mark is not ours: never listed, never pruned
        return true;
    }
}
