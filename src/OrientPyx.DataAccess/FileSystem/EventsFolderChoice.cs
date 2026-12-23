using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.DataAccess.Persistence;

namespace OrientPyx.DataAccess.FileSystem;

/// <inheritdoc cref="IEventsFolderChoice"/>
public sealed class EventsFolderChoice : IEventsFolderChoice
{
    public const string SuggestedFolderName = "OrientPyxEvents";

    private readonly IAppStore _appStore;

    public EventsFolderChoice(IAppStore appStore)
    {
        _appStore = appStore;
    }

    public string Suggested => Suggest(
        AppDatabasePaths.InstallDirectory,
        OperatingSystem.IsMacOS()
            ? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)
            : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        OperatingSystem.IsMacOS());

    public async Task<bool> IsNeededAsync(CancellationToken cancellationToken = default)
    {
        if (AppDatabasePaths.InstallDirectory is null)
            return false;
        var stored = await _appStore.GetPathsAsync(cancellationToken);
        return IsNeeded(stored?.EventsPath, AppDatabasePaths.DefaultEventsPath);
    }

    internal static bool IsNeeded(string? storedPath, string defaultPath) =>
        string.IsNullOrWhiteSpace(storedPath) && !HoldsCompetitions(defaultPath);

    public EventsFolderProblem Check(string? path) => Check(path, AppDatabasePaths.InstallDirectory);

    /// <summary>
    /// «OrientPyxEvents» beside the program's folder, or in <paramref name="fallbackRoot"/> when the program lies in a drive's
    /// root, in a folder the user cannot write to, or (macOS) in an Applications folder or a translocated copy.
    /// </summary>
    internal static string Suggest(string? installDirectory, string fallbackRoot, bool macOS)
    {
        var fallback = Path.Combine(fallbackRoot, SuggestedFolderName);
        if (string.IsNullOrEmpty(installDirectory))
            return fallback;
        var parent = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(installDirectory));
        if (string.IsNullOrEmpty(parent))
            return fallback;
        if (macOS && (Path.GetFileName(parent) == "Applications" || parent.Contains("/AppTranslocation/", StringComparison.Ordinal)))
            return fallback;

        var beside = Path.Combine(parent, SuggestedFolderName);
        return Check(beside, installDirectory) == EventsFolderProblem.None ? beside : fallback;
    }

    internal static EventsFolderProblem Check(string? path, string? installDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
            return EventsFolderProblem.Empty;

        string full;
        try
        {
            if (!Path.IsPathFullyQualified(path.Trim()))
                return EventsFolderProblem.NotAbsolute;
            full = Path.GetFullPath(path.Trim());
        }
        catch (Exception)
        {
            return EventsFolderProblem.NotAbsolute;
        }

        if (!string.IsNullOrEmpty(installDirectory) && AppDatabasePaths.IsSameOrInside(full, installDirectory))
            return EventsFolderProblem.InsideProgram;
        return CanWrite(full) ? EventsFolderProblem.None : EventsFolderProblem.NotWritable;
    }

    // Tries a throwaway folder in the nearest existing parent (a user may create folders, but not files, in C:\).
    private static bool CanWrite(string path)
    {
        try
        {
            var existing = path;
            while (!Directory.Exists(existing))
            {
                if (File.Exists(existing))
                    return false;
                existing = Path.GetDirectoryName(existing);
                if (string.IsNullOrEmpty(existing))
                    return false;               // no such drive
            }
            var probe = Path.Combine(existing, $".orientpyx-{Guid.NewGuid():N}");
            Directory.CreateDirectory(probe);
            Directory.Delete(probe);
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool HoldsCompetitions(string eventsPath)
    {
        try
        {
            return Directory.Exists(eventsPath) && Directory.EnumerateDirectories(eventsPath)
                .Any(d => File.Exists(Path.Combine(d, AppDatabasePaths.EventDatabaseFileName)));
        }
        catch (Exception)
        {
            return true;                        // unreadable: never talk the user into another folder
        }
    }
}
