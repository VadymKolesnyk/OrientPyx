using System.IO.Compression;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.AutoBackup;
using OrientPyx.Localization;
using OrientPyx.Presentation.Services;
using OrientPyx.Tests.Core.Network;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// «Файл → Резервні копії»: the «data only» archive (what is packed, that it imports like a full one, a vacuumed copy), the
/// settings (off by default, normalisation, stored per machine), the names and the retention (last N, hourly, marked copies
/// never touched), the engine (no change = no file), the service's copy when a day is closed and its failure classes.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class AutoBackupTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static string NewFolder(string name) =>
        Path.Combine(TestEnvironment.Instance.DataRoot, "auto-backup", $"{name}-{Guid.NewGuid():N}");

    private static AutoBackupSettings SettingsIn(string folder, int keepLast = 20) =>
        new AutoBackupSettings { Enabled = true, Folder = folder, KeepLast = keepLast }.Normalized();

    private static BackupFileInfo Copy(DateTime time, BackupKind kind = BackupKind.Regular, int? day = null) =>
        new(Path.Combine("b", BackupNaming.FileName("id", time, kind, day)), "id", time, kind, day, 1);

    // ── The «data only» archive

    [Fact]
    public async Task DataArchive_PacksOnlyTheAppsData_AndImportsLikeAFullOne()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("bk_data"));
        await c.AddControlsAsync(1, "S1", "31", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 F1");
        await c.AddRunnerAsync("Бігун А", "1", "801", "Ч21", CompetitionBuilder.At(10, 0));
        var folder = c.Summary.FolderPath;

        // What a real competition folder holds besides the database.
        var files = new[]
        {
            "views.json", "machine.json", "readme.txt", "old.opyx", "logs/activity.log",
            "day1/import.xml", "day1/readout.csv", "day1/notes.json", "day1/map.pdf", "day1/course.ocd", "day1/protocol.docx",
            "day1/results.html", "day1/20260906_411/Печать/big.pdf", "day1/20260906_411/inner.xml", "other/stray.xml",
        };
        foreach (var relative in files)
        {
            var path = Path.Combine(folder, relative.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, relative);
        }

        var archive = Sp.GetRequiredService<IEventArchiveService>();
        var store = Sp.GetRequiredService<IEventStore>();
        await store.ReleaseAsync(folder);
        var dir = NewFolder("data");
        Directory.CreateDirectory(dir);
        var dataPath = Path.Combine(dir, "data.opyx");
        var fullPath = Path.Combine(dir, "full.opyx");
        await archive.ExportAsync(c.Summary.Identifier, dataPath, ArchiveContent.Data);
        await archive.ExportAsync(c.Summary.Identifier, fullPath);

        var id = c.Summary.Identifier;
        var data = Names(dataPath);
        foreach (var yes in new[] { "event.db", "views.json", "machine.json", "day1/import.xml", "day1/readout.csv", "day1/notes.json", "app-shared.json", "plugins.json" })
            Assert.Contains($"{id}/{yes}", data);
        foreach (var no in new[] { "readme.txt", "old.opyx", "logs/activity.log", "day1/map.pdf", "day1/course.ocd", "day1/protocol.docx",
                     "day1/results.html", "day1/20260906_411/Печать/big.pdf", "day1/20260906_411/inner.xml", "other/stray.xml" })
            Assert.DoesNotContain($"{id}/{no}", data);

        // The full archive still has the rest (the default content did not change).
        var full = Names(fullPath);
        Assert.Contains($"{id}/day1/map.pdf", full);
        Assert.Contains($"{id}/logs/activity.log", full);

        // It imports like a full archive and the database opens and migrates.
        var copyId = id + "_data";
        var imported = await archive.ImportAsync(dataPath, copyId, overwrite: true);
        Assert.Equal(copyId, imported.Competition.Identifier);
        var participants = await store.GetParticipantsAsync(imported.Competition.FolderPath);
        Assert.Contains(participants, p => p.FullName.Contains("Бігун А"));
        Assert.False(File.Exists(Path.Combine(imported.Competition.FolderPath, "day1", "map.pdf")));

        // The packed database is the vacuumed copy: no free pages are left in it.
        var extracted = Path.Combine(dir, "event.db");
        using (var zip = ZipFile.OpenRead(dataPath))
            zip.GetEntry($"{id}/event.db")!.ExtractToFile(extracted);
        using (var connection = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={extracted};Pooling=False;Mode=ReadOnly"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA freelist_count";
            Assert.Equal(0L, Convert.ToInt64(command.ExecuteScalar()));
        }
    }

    private static List<string> Names(string archive)
    {
        using var zip = ZipFile.OpenRead(archive);
        return zip.Entries.Select(e => e.FullName).ToList();
    }

    // ── Settings

    [Fact]
    public async Task Settings_AreOffByDefault_NormalisedAndStoredPerMachine()
    {
        var fresh = new AutoBackupSettings();
        Assert.False(fresh.Enabled);
        Assert.Equal(5, fresh.IntervalMinutes);
        Assert.Equal(20, fresh.KeepLast);
        Assert.True(fresh.OnDayClose);
        Assert.True(fresh.OnExit);
        Assert.False(fresh.Hourly);

        // The switch needs a folder; a folder never switches it on; numbers are clamped.
        Assert.False(new AutoBackupSettings { Enabled = true, Folder = "  " }.Normalized().Enabled);
        Assert.False(new AutoBackupSettings { Folder = "x" }.Normalized().Enabled);
        var clamped = new AutoBackupSettings { Enabled = true, Folder = " C:\\b ", IntervalMinutes = 0, KeepLast = 9999 }.Normalized();
        Assert.Equal("C:\\b", clamped.Folder);
        Assert.Equal(1, clamped.IntervalMinutes);
        Assert.Equal(500, clamped.KeepLast);
        Assert.Equal(120, new AutoBackupSettings { IntervalMinutes = 999 }.Normalized().IntervalMinutes);
        Assert.Equal(1, new AutoBackupSettings { KeepLast = -3 }.Normalized().KeepLast);

        var service = Sp.GetRequiredService<IAppSettingsService>();
        var before = await service.GetAutoBackupSettingsAsync();
        try
        {
            await service.SaveAutoBackupSettingsAsync(new AutoBackupSettings
                { Enabled = true, Folder = "  D:\\copies ", IntervalMinutes = 7, KeepLast = 3, OnDayClose = false, OnExit = false, Hourly = true });
            var read = await service.GetAutoBackupSettingsAsync();
            Assert.True(read.Enabled);
            Assert.Equal("D:\\copies", read.Folder);
            Assert.Equal((7, 3, false, false, true), (read.IntervalMinutes, read.KeepLast, read.OnDayClose, read.OnExit, read.Hourly));

            // Switching off keeps the folder.
            read.Enabled = false;
            await service.SaveAutoBackupSettingsAsync(read);
            var off = await service.GetAutoBackupSettingsAsync();
            Assert.False(off.Enabled);
            Assert.Equal("D:\\copies", off.Folder);
        }
        finally
        {
            await service.SaveAutoBackupSettingsAsync(before);
        }
    }

    // ── Names and retention

    [Fact]
    public void Names_RoundTrip_AndOtherFilesAreNotBackups()
    {
        var time = new DateTime(2026, 9, 6, 14, 35, 7);
        foreach (var (kind, day, expected) in new (BackupKind, int?, string)[]
                 {
                     (BackupKind.Regular, null, "Осінь 2026 2026-09-06 14-35-07.opyx"),
                     (BackupKind.DayClosed, 2, "Осінь 2026 2026-09-06 14-35-07 [день 2 закрито].opyx"),
                     (BackupKind.Exit, null, "Осінь 2026 2026-09-06 14-35-07 [вихід].opyx"),
                     (BackupKind.Manual, null, "Осінь 2026 2026-09-06 14-35-07 [вручну].opyx"),
                 })
        {
            var name = BackupNaming.FileName("Осінь 2026", time, kind, day);
            Assert.Equal(expected, name);
            Assert.True(BackupNaming.TryParse(name, "Осінь 2026", out var t, out var k, out var d));
            Assert.Equal((time, kind, day), (t, k, d));
        }

        Assert.False(BackupNaming.TryParse("Осінь 2026 2026-09-06 14-35-07.opyx", "Інше", out _, out _, out _));
        Assert.False(BackupNaming.TryParse(".new-0123456789abcdef.opyx", "Осінь 2026", out _, out _, out _));
        Assert.False(BackupNaming.TryParse("Осінь 2026 2026-09-06 14-35-07 [чужа позначка].opyx", "Осінь 2026", out _, out _, out _));
        Assert.False(BackupNaming.TryParse("Осінь 2026 2026-09-06 14-35-07.zip", "Осінь 2026", out _, out _, out _));
    }

    [Fact]
    public void Retention_KeepsTheLastN_TheLastOfEachHour_AndNeverTouchesMarkedCopies()
    {
        // Six plain copies: 10:00, 10:20, 10:40, 11:00, 11:30, 12:05, and a marked copy of each kind older than all.
        var plain = new[] { (10, 0), (10, 20), (10, 40), (11, 0), (11, 30), (12, 5) }
            .Select(t => Copy(new DateTime(2026, 6, 6, t.Item1, t.Item2, 0))).ToList();
        var marked = new[]
        {
            Copy(new DateTime(2026, 6, 6, 8, 0, 0), BackupKind.DayClosed, 1),
            Copy(new DateTime(2026, 6, 6, 8, 1, 0), BackupKind.Exit),
            Copy(new DateTime(2026, 6, 6, 8, 2, 0), BackupKind.Manual),
        };
        var all = plain.Concat(marked).ToList();

        var last3 = BackupRetention.ToDelete(all, new AutoBackupSettings { KeepLast = 3 });
        Assert.Equal(new[] { "10:00", "10:20", "10:40" }, last3.OrderBy(c => c.Time).Select(c => $"{c.Time:HH:mm}"));
        Assert.DoesNotContain(last3, c => c.IsMarked);

        // «Hourly»: besides the last 3 (11:30, 12:05 and 11:00) the last copy of the 10 o'clock hour (10:40) stays.
        var hourly = BackupRetention.ToDelete(all, new AutoBackupSettings { KeepLast = 3, Hourly = true });
        Assert.Equal(new[] { "10:00", "10:20" }, hourly.OrderBy(c => c.Time).Select(c => $"{c.Time:HH:mm}"));

        Assert.Empty(BackupRetention.ToDelete(all, new AutoBackupSettings { KeepLast = 50 }));
        Assert.Empty(BackupRetention.ToDelete(marked, new AutoBackupSettings { KeepLast = 1 }));
    }

    // ── The engine

    [Fact]
    public async Task Engine_LeavesNoFileWhenNothingChanged_PrunesAndKeepsMarkedCopies()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("bk_engine"));
        await c.AddControlsAsync(1, "S1", "31", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 F1");
        await c.AddRunnerAsync("Бігун А", "1", "801", "Ч21", CompetitionBuilder.At(10, 0));
        var engine = Sp.GetRequiredService<AutoBackupEngine>();
        var backups = Sp.GetRequiredService<IBackupFolder>();
        var folder = NewFolder("engine");
        var settings = SettingsIn(folder, keepLast: 2);
        var id = c.Summary.Identifier;
        var path = c.Summary.FolderPath;

        var first = await engine.BackupAsync(path, settings, BackupKind.Regular, null, default);
        Assert.True(first.Created);
        Assert.True(first.Bytes > 0);
        Assert.Equal(Path.Combine(folder, id), Path.GetDirectoryName(first.Path));

        // Nothing changed: the same content, no new file (and no temp file left).
        var second = await engine.BackupAsync(path, settings, BackupKind.Regular, null, default);
        Assert.False(second.Created);
        Assert.Single(backups.List(folder, id));
        Assert.Empty(Directory.GetFiles(Path.Combine(folder, id), ".new-*"));

        // A marked copy is made even though a plain one has the same content; a second exit copy is a duplicate of it.
        var exit = await engine.BackupAsync(path, settings, BackupKind.Exit, null, default);
        Assert.True(exit.Created);
        Assert.False((await engine.BackupAsync(path, settings, BackupKind.Exit, null, default)).Created);
        // «Зробити копію зараз» always makes one.
        Assert.True((await engine.BackupAsync(path, settings, BackupKind.Manual, null, default)).Created);

        // Changes make plain copies; only the last two plain ones stay, every marked copy stays.
        for (var i = 0; i < 3; i++)
        {
            await c.AddRunnerAsync($"Бігун {i}", $"{10 + i}", $"{900 + i}", "Ч21", CompetitionBuilder.At(11, i));
            Assert.True((await engine.BackupAsync(path, settings, BackupKind.Regular, null, default)).Created);
            await Task.Delay(1100); // the name carries seconds
        }
        var listed = backups.List(folder, id);
        Assert.Equal(2, listed.Count(f => f.Kind == BackupKind.Regular));
        Assert.Equal(1, listed.Count(f => f.Kind == BackupKind.Exit));
        Assert.Equal(1, listed.Count(f => f.Kind == BackupKind.Manual));

        // The newest copy restores the competition as it was then.
        var archive = Sp.GetRequiredService<IEventArchiveService>();
        var newest = listed.Where(f => f.Kind == BackupKind.Regular).MaxBy(f => f.Time)!;
        var restored = await archive.ImportAsync(newest.Path, id + "_restored", overwrite: true);
        var store = Sp.GetRequiredService<IEventStore>();
        Assert.Equal(4, (await store.GetParticipantsAsync(restored.Competition.FolderPath)).Count);
    }

    [Fact]
    public void Failures_AreClassified()
    {
        Assert.Equal(AutoBackupFailureKind.FolderUnavailable, AutoBackupService.Classify(new DirectoryNotFoundException(), false));
        Assert.Equal(AutoBackupFailureKind.FolderUnavailable, AutoBackupService.Classify(new DriveNotFoundException(), false));
        Assert.Equal(AutoBackupFailureKind.AccessDenied, AutoBackupService.Classify(new UnauthorizedAccessException(), false));
        Assert.Equal(AutoBackupFailureKind.DiskFull, AutoBackupService.Classify(new IOException("full", unchecked((int)0x80070070)), false));
        Assert.Equal(AutoBackupFailureKind.HostUnavailable, AutoBackupService.Classify(new HttpRequestException("no host"), true));
        Assert.Equal(AutoBackupFailureKind.HostUnavailable, AutoBackupService.Classify(new InvalidOperationException("outer", new TimeoutException()), true));
        Assert.Equal(AutoBackupFailureKind.Unknown, AutoBackupService.Classify(new InvalidOperationException("?"), false));
        Assert.Equal(AutoBackupFailureKind.FolderUnavailable,
            AutoBackupService.Classify(new InvalidOperationException("wrapper", new DirectoryNotFoundException()), false));
    }

    // ── The service

    [Fact]
    public async Task Service_MakesAMarkedCopyWhenADayIsClosed_AndNeverBeforeItIsEnabled()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("bk_day"), dayCount: 2);
        await c.AddControlsAsync(1, "S1", "31", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 F1");
        await c.AddRunnerAsync("Бігун А", "1", "801", "Ч21", CompetitionBuilder.At(10, 0));
        await c.SelectAsync();
        var folder = NewFolder("service");
        var backups = Sp.GetRequiredService<IBackupFolder>();
        var settingsService = Sp.GetRequiredService<IAppSettingsService>();
        var before = await settingsService.GetAutoBackupSettingsAsync();

        var service = new AutoBackupService(
            settingsService,
            Sp.GetRequiredService<AutoBackupEngine>(),
            Sp.GetRequiredService<IEventStore>(),
            Sp.GetRequiredService<ISessionService>(),
            Sp.GetRequiredService<IDataChangeBus>(),
            Sp.GetRequiredService<IWorkspaceMode>(),
            Sp.GetRequiredService<ILocalizationService>(),
            new BackgroundActivityService(),
            Sp.GetRequiredService<IActivityLog>());
        try
        {
            // A folder alone does not switch it on: no copies.
            await settingsService.SaveAutoBackupSettingsAsync(new AutoBackupSettings { Folder = folder });
            await service.StartAsync();
            Assert.False(service.IsRunning);
            await c.AddRunnerAsync("Бігун Б", "2", "802", "Ч21", CompetitionBuilder.At(10, 1));
            await Task.Delay(1500);
            Assert.Empty(backups.List(folder, c.Summary.Identifier));

            // Switched on: the open competition gets its first copy at once.
            await service.ApplyAsync(new AutoBackupSettings { Enabled = true, Folder = folder, IntervalMinutes = 1 });
            Assert.True(service.IsRunning);
            await Eventually(() => backups.List(folder, c.Summary.Identifier).Count == 1, "the first copy");
            Assert.NotNull(service.LastBackupAt);

            // Closing day 1 makes a marked copy at once (not at the next interval), whoever closed it.
            await Task.Delay(1500);
            var editor = Sp.GetRequiredService<ICompetitionEditorService>();
            await editor.SetDayLockedAsync(c.Day(1).Id, true);
            await Eventually(() => backups.List(folder, c.Summary.Identifier).Any(f => f is { Kind: BackupKind.DayClosed, DayNumber: 1 }),
                "the day-closed copy");

            // Switched off again (the folder stays): the loop stops.
            await service.ApplyAsync(new AutoBackupSettings { Enabled = false, Folder = folder });
            Assert.False(service.IsRunning);
            Assert.Equal(folder, (await settingsService.GetAutoBackupSettingsAsync()).Folder);
        }
        finally
        {
            service.Stop();
            await settingsService.SaveAutoBackupSettingsAsync(before);
        }
    }

    private static async Task Eventually(Func<bool> condition, string what)
    {
        var limit = DateTime.UtcNow.AddSeconds(30);
        while (!condition())
        {
            if (DateTime.UtcNow > limit)
                Assert.Fail($"Timed out waiting for {what}.");
            await Task.Delay(100);
        }
    }
}

/// <summary>A station asks its host for the «data only» archive: it comes without the files the backups leave out.</summary>
[Collection(AppCollection.Name)]
public sealed class AutoBackupStationTests : IClassFixture<LoopbackHostFixture>
{
    private readonly LoopbackHostFixture _f;

    public AutoBackupStationTests(LoopbackHostFixture fixture) => _f = fixture;

    [Fact]
    public async Task Station_DownloadsOnlyTheData()
    {
        var c = await CompetitionBuilder.CreateAsync(_f.HostServices, TestIds.Next("bk_net"));
        var dayFolder = Path.Combine(c.Summary.FolderPath, "day1");
        Directory.CreateDirectory(dayFolder);
        await File.WriteAllTextAsync(Path.Combine(dayFolder, "map.pdf"), "pdf");
        await File.WriteAllTextAsync(Path.Combine(dayFolder, "import.xml"), "<x/>");

        var archive = _f.StationServices.GetRequiredService<IEventArchiveService>();
        var dir = Path.Combine(TestEnvironment.Instance.DataRoot, "auto-backup", $"station-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var dataPath = Path.Combine(dir, "data.opyx");
        var fullPath = Path.Combine(dir, "full.opyx");
        await archive.ExportAsync(c.Summary.Identifier, dataPath, ArchiveContent.Data);
        await archive.ExportAsync(c.Summary.Identifier, fullPath);

        var id = c.Summary.Identifier;
        using (var zip = ZipFile.OpenRead(dataPath))
        {
            var names = zip.Entries.Select(e => e.FullName).ToList();
            Assert.Contains($"{id}/event.db", names);
            Assert.Contains($"{id}/day1/import.xml", names);
            Assert.DoesNotContain($"{id}/day1/map.pdf", names);
        }
        using (var zip = ZipFile.OpenRead(fullPath))
            Assert.Contains($"{id}/day1/map.pdf", zip.Entries.Select(e => e.FullName));
    }
}
