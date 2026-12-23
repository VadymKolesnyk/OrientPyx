using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Services.AutoBackup;

/// <summary>What a backup call did.</summary>
/// <param name="Created">False when the content equals the last copy (nothing was written).</param>
/// <param name="Path">The new file when created.</param>
/// <param name="Bytes">Its size.</param>
/// <param name="Pruned">How many old plain copies were removed.</param>
/// <param name="Elapsed">How long the export took.</param>
public sealed record BackupOutcome(bool Created, string? Path, long Bytes, int Pruned, TimeSpan Elapsed);

/// <summary>
/// One backup of one competition: «data only» export to a temp file in the backup folder, compare its content hash with
/// the last copy (no change = no file), name it, prune. The scheduling (which competition, when) is
/// <c>AutoBackupService</c>'s; this is the part a test can run over a real folder.
/// </summary>
public sealed class AutoBackupEngine
{
    private readonly IEventArchiveService _archive;
    private readonly IBackupFolder _folder;

    // The content hash of copies already read (the files never change), so a tick reads at most the new one.
    private readonly Dictionary<string, string> _hashes = new(StringComparer.OrdinalIgnoreCase);

    public AutoBackupEngine(IEventArchiveService archive, IBackupFolder folder)
    {
        _archive = archive;
        _folder = folder;
    }

    /// <summary>The identifier of a competition from the path the store knows it by (a host's folder, a station's identifier).</summary>
    public static string IdentifierOf(string eventPath) =>
        Path.GetFileName(eventPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));

    public async Task<BackupOutcome> BackupAsync(
        string eventPath, AutoBackupSettings settings, BackupKind kind, int? dayNumber, CancellationToken cancellationToken)
    {
        var identifier = IdentifierOf(eventPath);
        var directory = _folder.CompetitionFolder(settings.Folder, identifier);
        _folder.EnsureFolder(directory);

        var temp = Path.Combine(directory, $".new-{Guid.NewGuid():N}{BackupNaming.Extension}");
        var clock = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            await _archive.ExportAsync(identifier, temp, ArchiveContent.Data, cancellationToken);
            var elapsed = clock.Elapsed;
            var hash = _folder.ContentHash(temp);

            var existing = _folder.List(settings.Folder, identifier);
            if (kind is not (BackupKind.Manual or BackupKind.BeforeClear) && IsDuplicate(existing, hash, kind))
                return new BackupOutcome(false, null, 0, 0, elapsed);

            var time = DateTime.Now;
            string target;
            // A second copy within the same second (a day closed right after a tick) would take the same name.
            while (_folder.Exists(target = Path.Combine(directory, BackupNaming.FileName(identifier, time, kind, dayNumber))))
                time = time.AddSeconds(1);
            _folder.Move(temp, target);
            _hashes[target] = hash;
            var bytes = _folder.Length(target);

            var pruned = 0;
            if (kind == BackupKind.Regular)
                pruned = Prune(settings, identifier);
            return new BackupOutcome(true, target, bytes, pruned, elapsed);
        }
        finally
        {
            _folder.Delete(temp);
        }
    }

    /// <summary>Removes the plain copies beyond the retention (marked ones are never removed). Returns how many.</summary>
    public int Prune(AutoBackupSettings settings, string identifier)
    {
        var removed = 0;
        foreach (var old in BackupRetention.ToDelete(_folder.List(settings.Folder, identifier), settings))
        {
            _folder.Delete(old.Path);
            _hashes.Remove(old.Path);
            removed++;
        }
        return removed;
    }

    // A plain copy is a duplicate of the newest copy of any kind; a marked one (permanent) only of a marked copy,
    // since a plain copy with the same content may be pruned later.
    private bool IsDuplicate(IReadOnlyList<BackupFileInfo> existing, string hash, BackupKind kind)
    {
        var candidates = kind == BackupKind.Regular ? existing : existing.Where(c => c.IsMarked).ToList();
        var last = candidates.OrderByDescending(c => c.Time).FirstOrDefault();
        if (last is null)
            return false;
        if (!_hashes.TryGetValue(last.Path, out var lastHash))
        {
            try
            {
                lastHash = _folder.ContentHash(last.Path);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException)
            {
                return false; // an unreadable last copy is not a reason to skip a new one
            }
            _hashes[last.Path] = lastHash;
        }
        return string.Equals(lastHash, hash, StringComparison.Ordinal);
    }
}
