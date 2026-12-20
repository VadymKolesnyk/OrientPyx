namespace OrientPyx.BusinessLogic.Models;

/// <summary>
/// «Файл → Резервні копії» of this computer: the folder the automatic backups (small «data only» .opyx archives) go to, how
/// often, how many are kept. Per machine (app.db). Off by default; choosing a folder does not switch it on.
/// </summary>
public sealed class AutoBackupSettings
{
    public const int DefaultIntervalMinutes = 5;
    public const int MinIntervalMinutes = 1;
    public const int MaxIntervalMinutes = 120;
    public const int DefaultKeepLast = 20;
    public const int MinKeepLast = 1;
    public const int MaxKeepLast = 500;

    /// <summary>The explicit switch. Never set by choosing a folder; switching off keeps the folder.</summary>
    public bool Enabled { get; set; }

    /// <summary>The folder (an absolute path on this computer); blank = not chosen.</summary>
    public string Folder { get; set; } = string.Empty;

    public int IntervalMinutes { get; set; } = DefaultIntervalMinutes;

    /// <summary>How many plain copies of a competition are kept (marked copies are never pruned).</summary>
    public int KeepLast { get; set; } = DefaultKeepLast;

    /// <summary>A permanent copy when a day is closed.</summary>
    public bool OnDayClose { get; set; } = true;

    /// <summary>A permanent copy when the program exits.</summary>
    public bool OnExit { get; set; } = true;

    /// <summary>Besides the last ones, keep the last copy of every hour.</summary>
    public bool Hourly { get; set; }

    public bool HasFolder => Folder.Trim().Length > 0;

    /// <summary>True when the service should run: switched on and a folder is chosen.</summary>
    public bool IsActive => Enabled && HasFolder;

    /// <summary>A copy with a trimmed folder, the numbers in range, and «on» only with a folder.</summary>
    public AutoBackupSettings Normalized()
    {
        var folder = (Folder ?? string.Empty).Trim();
        return new AutoBackupSettings
        {
            Enabled = Enabled && folder.Length > 0,
            Folder = folder,
            IntervalMinutes = Math.Clamp(IntervalMinutes, MinIntervalMinutes, MaxIntervalMinutes),
            KeepLast = Math.Clamp(KeepLast, MinKeepLast, MaxKeepLast),
            OnDayClose = OnDayClose,
            OnExit = OnExit,
            Hourly = Hourly,
        };
    }
}
