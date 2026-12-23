namespace OrientPyx.BusinessLogic.Models;

/// <summary>What kind of copy a backup file is. Everything but <see cref="Regular"/> is «marked» and never pruned.</summary>
public enum BackupKind
{
    /// <summary>The periodic copy (pruned to the last N, and the last of each hour with «Hourly»).</summary>
    Regular,

    /// <summary>Made when a day was closed: «… [день 2 закрито].opyx».</summary>
    DayClosed,

    /// <summary>Made when the program exits: «… [вихід].opyx».</summary>
    Exit,

    /// <summary>Made by «Зробити копію зараз»: «… [вручну].opyx».</summary>
    Manual,

    /// <summary>Made before the day's read-outs are cleared: «… [перед очищенням].opyx».</summary>
    BeforeClear,
}

/// <summary>One backup file in the backup folder.</summary>
/// <param name="Path">The file's full path.</param>
/// <param name="Identifier">The competition's identifier (the sub-folder name).</param>
/// <param name="Time">When the copy was made (from its name, local time).</param>
/// <param name="Kind">Regular or marked.</param>
/// <param name="DayNumber">The closed day for <see cref="BackupKind.DayClosed"/>.</param>
/// <param name="Bytes">The file size.</param>
public sealed record BackupFileInfo(string Path, string Identifier, DateTime Time, BackupKind Kind, int? DayNumber, long Bytes)
{
    /// <summary>A marked copy is never pruned.</summary>
    public bool IsMarked => Kind != BackupKind.Regular;
}
