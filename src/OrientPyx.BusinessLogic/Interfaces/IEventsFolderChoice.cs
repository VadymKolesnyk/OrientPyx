namespace OrientPyx.BusinessLogic.Interfaces;

/// <summary>Why a folder cannot hold the competitions.</summary>
public enum EventsFolderProblem
{
    None,

    /// <summary>Nothing entered.</summary>
    Empty,

    /// <summary>Not a full path (or not a path at all).</summary>
    NotAbsolute,

    /// <summary>Inside the program's own folder: an update replaces it and an uninstall deletes it.</summary>
    InsideProgram,

    /// <summary>The folder cannot be created or written to.</summary>
    NotWritable
}

/// <summary>
/// The choice of the competitions folder on this computer: whether the first start has to ask for it, what to suggest
/// and whether a chosen folder is safe.
/// </summary>
public interface IEventsFolderChoice
{
    /// <summary>The folder offered on the first start: «OrientPyxEvents» beside the program.</summary>
    string Suggested { get; }

    /// <summary>
    /// True for an installed or portable program with no folder chosen yet and no competitions in the default one — so an
    /// update never asks a user who already has competitions there. Always false for a build run from source.
    /// </summary>
    Task<bool> IsNeededAsync(CancellationToken cancellationToken = default);

    /// <summary>Checks a folder; it need not exist yet and is not created.</summary>
    EventsFolderProblem Check(string? path);
}
