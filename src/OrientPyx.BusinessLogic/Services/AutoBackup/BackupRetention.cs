using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.AutoBackup;

/// <summary>What the pruning removes: only unmarked copies; marked ones (day closed, exit, manual) are never touched.</summary>
public static class BackupRetention
{
    /// <summary>
    /// The copies to delete: of the plain ones the newest <see cref="AutoBackupSettings.KeepLast"/> stay and, with
    /// <see cref="AutoBackupSettings.Hourly"/>, the last copy of every hour too (not a separate file — a retention rule).
    /// </summary>
    public static IReadOnlyList<BackupFileInfo> ToDelete(IEnumerable<BackupFileInfo> copies, AutoBackupSettings settings)
    {
        var plain = copies.Where(c => !c.IsMarked).OrderByDescending(c => c.Time).ToList();
        var keep = new HashSet<string>(plain.Take(Math.Max(1, settings.KeepLast)).Select(c => c.Path), StringComparer.OrdinalIgnoreCase);
        if (settings.Hourly)
        {
            // Newest first, so the first copy met in an hour is that hour's last one.
            var hours = new HashSet<DateTime>();
            foreach (var copy in plain)
                if (hours.Add(new DateTime(copy.Time.Year, copy.Time.Month, copy.Time.Day, copy.Time.Hour, 0, 0)))
                    keep.Add(copy.Path);
        }
        return plain.Where(c => !keep.Contains(c.Path)).ToList();
    }
}
