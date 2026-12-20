using OrientPyx.BusinessLogic.Models;

namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>
/// The files of the automatic backups (DataAccess): the backup folder of this computer, one sub-folder per competition.
/// Not routed over the network — a station keeps its own copies on its own disk.
/// </summary>
public interface IBackupFolder
{
    /// <summary>The sub-folder of a competition inside the backup folder.</summary>
    string CompetitionFolder(string backupFolder, string identifier);

    /// <summary>Creates a folder (and its parents) when missing. Throws the IO exception that says why not.</summary>
    void EnsureFolder(string path);

    /// <summary>The backups of one competition in its sub-folder (any other file is ignored); empty when there are none.</summary>
    IReadOnlyList<BackupFileInfo> List(string backupFolder, string identifier);

    /// <summary>
    /// A hash of an archive's content: the entries' names and uncompressed bytes — not the zip's own time stamps or the
    /// SQLite header's change counters — so two exports of the same data give the same value.
    /// </summary>
    string ContentHash(string archivePath);

    /// <summary>Moves a finished temp archive to its final name.</summary>
    void Move(string from, string to);

    bool Exists(string path);

    long Length(string path);

    /// <summary>Deletes a file; a missing one is no error.</summary>
    void Delete(string path);
}
