namespace OrientPyx.BusinessLogic.Models;

/// <summary>What a competition archive packs.</summary>
public enum ArchiveContent
{
    /// <summary>The whole competition folder (the normal «Зберегти архів»).</summary>
    Full = 0,

    /// <summary>
    /// The app's own data only (the automatic backups): event.db (vacuumed copy), the root *.json and the *.xml / *.csv / *.json of
    /// the day folders. No PDF, OCAD, Word, HTML, nested folders, logs or archives. Imports like a full archive.
    /// </summary>
    Data = 1,
}
