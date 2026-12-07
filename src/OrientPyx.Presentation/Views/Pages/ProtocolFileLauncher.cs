using Avalonia.Platform.Storage;
using OrientPyx.Presentation.Services;

namespace OrientPyx.Presentation.Views.Pages;

/// <summary>
/// Opens a just-saved protocol file in the OS default application (Word for .docx). Best-effort: a local file
/// path is opened through <see cref="FileReveal.TryOpenFile"/>; anything that isn't a local path, or any launch failure, is silently
/// ignored (the file is already saved — opening it is a convenience, not a requirement).
/// </summary>
internal static class ProtocolFileLauncher
{
    public static void TryOpen(IStorageFile file) => TryOpen(file.TryGetLocalPath());

    /// <summary>Opens a local path. Used after a save that may have landed on a different name than the
    /// picked file (a locked target is saved beside it), so the launched file is the one actually written.</summary>
    public static void TryOpen(string? path)
    {
        // The OS picks the registered handler (Word / Pages / LibreOffice); a failure is swallowed there.
        FileReveal.TryOpenFile(path);
    }
}
