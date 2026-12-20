using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.AutoBackup;
using OrientPyx.DataAccess.Persistence;

namespace OrientPyx.DataAccess.FileSystem;

/// <summary>The files of the automatic backups: <c>&lt;backup folder&gt;\&lt;identifier&gt;\&lt;identifier&gt; yyyy-MM-dd HH-mm-ss[ mark].opyx</c>.</summary>
public sealed class BackupFolder : IBackupFolder
{
    public string CompetitionFolder(string backupFolder, string identifier) => Path.Combine(backupFolder, identifier);

    public void EnsureFolder(string path) => Directory.CreateDirectory(path);

    public bool Exists(string path) => File.Exists(path);

    public long Length(string path) => new FileInfo(path).Length;

    public IReadOnlyList<BackupFileInfo> List(string backupFolder, string identifier)
    {
        var directory = CompetitionFolder(backupFolder, identifier);
        if (!Directory.Exists(directory))
            return [];
        var result = new List<BackupFileInfo>();
        foreach (var file in Directory.EnumerateFiles(directory, "*" + BackupNaming.Extension))
        {
            if (!BackupNaming.TryParse(Path.GetFileName(file), identifier, out var time, out var kind, out var day))
                continue;
            try
            {
                result.Add(new BackupFileInfo(file, identifier, time, kind, day, new FileInfo(file).Length));
            }
            catch (IOException)
            {
                // gone between the listing and the size
            }
        }
        return result.OrderByDescending(c => c.Time).ToList();
    }

    // SQLite's header holds two counters that change on every write (file change counter at 24, version-valid-for at 92):
    // a write that changed nothing in the archive must not make a new copy, so they are zeroed in the hash.
    public string ContentHash(string archivePath)
    {
        using var zip = ZipFile.OpenRead(archivePath);
        using var total = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[64 * 1024];
        foreach (var entry in zip.Entries.OrderBy(e => e.FullName, StringComparer.Ordinal))
        {
            total.AppendData(Encoding.UTF8.GetBytes(entry.FullName));
            total.AppendData(BitConverter.GetBytes(entry.Length));
            var isDatabase = entry.FullName.EndsWith("/" + AppDatabasePaths.EventDatabaseFileName, StringComparison.OrdinalIgnoreCase);
            using var stream = entry.Open();
            long offset = 0;
            int read;
            while ((read = stream.Read(buffer, 0, buffer.Length)) > 0)
            {
                if (isDatabase)
                    foreach (var counter in new[] { 24, 92 })
                        for (var i = counter; i < counter + 4; i++)
                            if (i >= offset && i < offset + read)
                                buffer[i - offset] = 0;
                total.AppendData(buffer.AsSpan(0, read));
                offset += read;
            }
        }
        return Convert.ToHexString(total.GetHashAndReset());
    }

    public void Move(string from, string to) => File.Move(from, to, overwrite: false);

    public void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // a leftover temp file is harmless; a copy held open is pruned on a later tick
        }
    }
}
