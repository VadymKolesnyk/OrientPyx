using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.DataAccess.FileSystem;
using OrientPyx.DataAccess.Persistence;

namespace OrientPyx.Tests.Core;

/// <summary>
/// The competitions folder of the first start and of «Шляхи даних»: suggested beside the program, refused inside it (an
/// update or an uninstall erases that folder), and checking never leaves anything on the disk.
/// </summary>
public sealed class EventsFolderChoiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "orientpyx-tests", "events-folder-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { }
    }

    private string Scratch() => Directory.CreateDirectory(Path.Combine(_root, Guid.NewGuid().ToString("N"))).FullName;

    [Fact]
    public void SuggestedBesideTheProgram()
    {
        var scratch = Scratch();
        var install = Path.Combine(scratch, "Programs", "OrientPyx");
        Assert.Equal(Path.Combine(scratch, "Programs", "OrientPyxEvents"), EventsFolderChoice.Suggest(install, scratch, macOS: false));
        Assert.False(Directory.Exists(Path.Combine(scratch, "Programs")));
    }

    [Fact]
    public void SuggestedInTheFallbackWhenTheProgramHasNoUsableParent()
    {
        var home = Scratch();
        var fallback = Path.Combine(home, "OrientPyxEvents");
        Assert.Equal(fallback, EventsFolderChoice.Suggest(null, home, macOS: false));
        Assert.Equal(fallback, EventsFolderChoice.Suggest(Path.GetPathRoot(home), home, macOS: false));
        Assert.Equal(fallback, EventsFolderChoice.Suggest(Path.Combine(home, "Applications", "OrientPyx.app"), home, macOS: true));
    }

    [Fact]
    public void AnyFolderInsideTheProgramIsRefused()
    {
        var scratch = Scratch();
        var install = Path.Combine(scratch, "OrientPyx");
        foreach (var inside in new[]
                 {
                     install, install + Path.DirectorySeparatorChar, Path.Combine(install, "events"),
                     Path.Combine(install, "current", "events"), Path.Combine(scratch, "x", "..", "OrientPyx", "events"),
                     Path.Combine(scratch, "ORIENTPYX", "events"),
                 })
            Assert.Equal(EventsFolderProblem.InsideProgram, EventsFolderChoice.Check(inside, install));

        // A name that only starts the same is another folder.
        Assert.Equal(EventsFolderProblem.None, EventsFolderChoice.Check(Path.Combine(scratch, "OrientPyxEvents"), install));
        Assert.Empty(Directory.EnumerateFileSystemEntries(scratch));
    }

    [Fact]
    public void BlankRelativeAndUnusablePathsAreRefused()
    {
        var scratch = Scratch();
        Assert.Equal(EventsFolderProblem.Empty, EventsFolderChoice.Check("  ", null));
        Assert.Equal(EventsFolderProblem.NotAbsolute, EventsFolderChoice.Check("events", null));
        var file = Path.Combine(scratch, "file");
        File.WriteAllText(file, "");
        Assert.Equal(EventsFolderProblem.NotWritable, EventsFolderChoice.Check(Path.Combine(file, "events"), null));
    }

    [Fact]
    public void AskedOnlyWithNoFolderChosenAndNoCompetitionsYet()
    {
        var events = Scratch();
        Assert.True(EventsFolderChoice.IsNeeded(null, Path.Combine(events, "missing")));
        Directory.CreateDirectory(Path.Combine(events, "logs"));            // the program's own logs are no competition
        Assert.True(EventsFolderChoice.IsNeeded("", events));
        Assert.False(EventsFolderChoice.IsNeeded(Path.Combine(events, "chosen"), events));

        Directory.CreateDirectory(Path.Combine(events, "kubok"));
        File.WriteAllText(Path.Combine(events, "kubok", "event.db"), "");
        Assert.False(EventsFolderChoice.IsNeeded("", events));
    }

    [Fact]
    public void ABuildFromSourceHasNoInstallDirectory() => Assert.Null(AppDatabasePaths.InstallDirectory);
}
