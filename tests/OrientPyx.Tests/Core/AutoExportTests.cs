using System.Text;
using System.Xml.Linq;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services.AutoExport;
using OrientPyx.DataAccess.FileSystem;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// «Онлайн-результати → Автоекспорт»: the folder writer (the file appears, an unchanged content — the IOF createTime aside — is not
/// rewritten, no «.tmp» is left, a wrong folder is a classified failure, a folder watcher like LiveResults Client's is told
/// about every write), the program after a write (gets the written
/// path, runs without a shell, a failing one is reported and retried, never thrown), the command-line split, and a tick
/// over a real competition: valid IOF XML, only the changed file rewritten after a read-out.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class AutoExportTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static string NewFolder(string name) =>
        Path.Combine(TestEnvironment.Instance.DataRoot, "auto-export", $"{name}-{Guid.NewGuid():N}");

    private static byte[] Xml(string createTime, string body) =>
        Encoding.UTF8.GetBytes($"<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<ResultList xmlns=\"http://www.orienteering.org/datastandard/3.0\" iofVersion=\"3.0\" createTime=\"{createTime}\" creator=\"t\">{body}</ResultList>\n");

    // A program that prints its arguments, and one that fails — without a shell of our own (cmd.exe / sh are the
    // program itself here).
    private static (string Program, string Arguments) Echo(string arguments) => OperatingSystem.IsWindows()
        ? (Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/c echo " + arguments)
        : ("/bin/echo", arguments);

    private static (string Program, string Arguments) Exit(int code) => OperatingSystem.IsWindows()
        ? (Path.Combine(Environment.SystemDirectory, "cmd.exe"), $"/c exit {code}")
        : ("/bin/sh", $"-c \"exit {code}\"");

    [Fact]
    public async Task Writer_WritesAtomically_AndLeavesAnUnchangedFileAlone()
    {
        var writer = new AutoExportWriter();
        var folder = Path.Combine(NewFolder("writer"), "not-yet-there");
        var first = Xml("2026-06-06T10:00:00+03:00", "<a/>");

        var written = await writer.WriteAsync(folder, "results.xml", first);
        Assert.Equal(AutoExportFileOutcome.Written, written.Outcome);
        Assert.Equal(Path.Combine(folder, "results.xml"), written.FullPath);
        Assert.Equal(first, await File.ReadAllBytesAsync(written.FullPath));
        var stamp = File.GetLastWriteTimeUtc(written.FullPath);

        // The same content built a minute later: only createTime differs — not rewritten (the file keeps the old one).
        await Task.Delay(50);
        var again = await writer.WriteAsync(folder, "results.xml", Xml("2026-06-06T10:01:00+03:00", "<a/>"));
        Assert.Equal(AutoExportFileOutcome.Unchanged, again.Outcome);
        Assert.Equal(first, await File.ReadAllBytesAsync(written.FullPath));
        Assert.Equal(stamp, File.GetLastWriteTimeUtc(written.FullPath));

        // A fresh writer (the app started anew) compares with what is on disk.
        Assert.Equal(AutoExportFileOutcome.Unchanged,
            (await new AutoExportWriter().WriteAsync(folder, "results.xml", Xml("2026-06-06T11:00:00+03:00", "<a/>"))).Outcome);

        var changed = Xml("2026-06-06T10:02:00+03:00", "<b/>");
        Assert.Equal(AutoExportFileOutcome.Written, (await writer.WriteAsync(folder, "results.xml", changed)).Outcome);
        Assert.Equal(changed, await File.ReadAllBytesAsync(written.FullPath));

        // Deleted by someone: written again.
        File.Delete(written.FullPath);
        Assert.Equal(AutoExportFileOutcome.Written, (await writer.WriteAsync(folder, "results.xml", changed)).Outcome);

        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));

        var relative = await Assert.ThrowsAsync<AutoExportException>(() => writer.WriteAsync("relative/folder", "results.xml", first));
        Assert.Equal(AutoExportFailureKind.FolderUnavailable, relative.Kind);
    }

    // LiveResults Client watches its folder only for writes to «*.xml» (NotifyFilter = LastWrite, the Changed event),
    // reads the file it is told about and deletes it. A file moved into place is no write: the writer must say so itself.
    [Fact]
    public async Task Writer_TellsAFolderWatcherLikeLiveResultsAboutEveryWrite()
    {
        if (!OperatingSystem.IsWindows())
            return; // LiveResults Client runs on Windows only; other systems report folder changes their own way
        var folder = NewFolder("watched");
        Directory.CreateDirectory(folder);
        var changed = 0;
        using var watcher = new FileSystemWatcher(folder)
        {
            Filter = "*.xml",
            NotifyFilter = NotifyFilters.LastWrite,
            IncludeSubdirectories = false
        };
        watcher.Changed += (_, _) => Interlocked.Increment(ref changed);
        watcher.EnableRaisingEvents = true;
        var writer = new AutoExportWriter();

        async Task<int> ToldAfter(byte[] content)
        {
            Interlocked.Exchange(ref changed, 0);
            await writer.WriteAsync(folder, "results.xml", content);
            for (var i = 0; i < 40 && Volatile.Read(ref changed) == 0; i++)
                await Task.Delay(50);
            await Task.Delay(200);
            return Volatile.Read(ref changed);
        }

        Assert.True(await ToldAfter(Xml("2026-06-06T10:00:00+03:00", "<a/>")) > 0);    // a new file
        Assert.True(await ToldAfter(Xml("2026-06-06T10:01:00+03:00", "<b/>")) > 0);    // over the old one
        File.Delete(Path.Combine(folder, "results.xml"));                               // read and deleted by LiveResults
        Assert.True(await ToldAfter(Xml("2026-06-06T10:02:00+03:00", "<b/>")) > 0);    // the same content again
        Assert.Equal(0, await ToldAfter(Xml("2026-06-06T10:03:00+03:00", "<b/>")));    // unchanged: not written, not told
    }

    [Fact]
    public async Task Command_GetsTheArgumentsAsTyped_AndAFailureIsAResult()
    {
        var writer = new AutoExportWriter();
        var folder = NewFolder("command");
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, "results.xml");

        var (echo, echoArgs) = Echo(AutoExportSettings.FilePlaceholder);
        var ok = await writer.RunCommandAsync(echo, AutoExportCommandLine.Expand(echoArgs, file), folder, TimeSpan.FromSeconds(30));
        Assert.Equal(0, ok.ExitCode);
        Assert.True(ok.Succeeded);
        Assert.Contains(file, ok.Output);

        var (exit, exitArgs) = Exit(3);
        var failed = await writer.RunCommandAsync(exit, AutoExportCommandLine.Split(exitArgs), folder, TimeSpan.FromSeconds(30));
        Assert.Equal(3, failed.ExitCode);
        Assert.False(failed.Succeeded);

        var missing = await writer.RunCommandAsync(Path.Combine(folder, "no-such-program.exe"), [], folder, TimeSpan.FromSeconds(30));
        Assert.Null(missing.ExitCode);
        Assert.NotNull(missing.StartError);
    }

    [Fact]
    public void CommandLine_SplitsLikeAShell_ButNeverRunsOne()
    {
        Assert.Equal(["/c", "echo", "a b", "c\"d", ""], AutoExportCommandLine.Split("/c  echo \"a b\" \"c\"\"d\" \"\""));
        Assert.Equal(["put", "D:\\my live\\results.xml", "x;rm"],
            AutoExportCommandLine.Expand("put {FILE} x;rm", "D:\\my live\\results.xml"));
        Assert.Equal(["\"put D:\\x.xml\" exit"], AutoExportCommandLine.Split("\"\"\"put {file}\"\" exit\"")
            .Select(a => a.Replace("{file}", "D:\\x.xml")).ToList());
        Assert.True(AutoExportCommandLine.NamesFile("-u {file}"));
        Assert.False(AutoExportCommandLine.NamesFile("sync"));
    }

    [Fact]
    public void Settings_AreNormalized()
    {
        var s = new AutoExportSettings { Prefix = " cup/2026:", IntervalSeconds = 1, Folder = "  D:\\live " }.Normalized();
        Assert.Equal("cup2026", s.Prefix);
        Assert.Equal(AutoExportSettings.MinIntervalSeconds, s.IntervalSeconds);
        Assert.Equal("D:\\live", s.Folder);
        Assert.Equal("cup2026results.xml", s.FileName(IofListKind.ResultList));
        Assert.Equal("startlist.xml", new AutoExportSettings().FileName(IofListKind.StartList));
    }

    [Fact]
    public async Task Tick_WritesValidIofFiles_ThenOnlyWhatChanged_AndRetriesAFailedCommand()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("autoexp"), name: "Автоекспорт тесту");
        await c.AddControlsAsync(1, "S1", "31", "32", "F1");
        await c.AddGroupAsync("Ч21", "S1 31 32 F1");
        await c.AddRunnerAsync("Бігун А", "1", "701", "Ч21", CompetitionBuilder.At(10, 0), p => p.Coach = "Коваль О.");
        await c.AddRunnerAsync("Бігун Б", "2", "702", "Ч21", CompetitionBuilder.At(10, 2));
        await c.AddReadoutAsync(1, "701", "31 32", CompetitionBuilder.At(10, 0), CompetitionBuilder.At(10, 25));
        await c.SelectAsync();

        var service = Sp.GetRequiredService<IAutoExportService>();
        var folder = NewFolder("tick");
        var (echo, echoArgs) = Echo(AutoExportSettings.FilePlaceholder);
        var settings = new AutoExportSettings { Folder = folder, Prefix = "t_", CommandPath = echo, CommandArguments = echoArgs };
        var run = new AutoExportRun(settings, c.Day(1).Id, "День", "етап");

        var first = await service.ExportAsync(run);
        Assert.Equal(["t_results.xml", "t_startlist.xml"], first.Files.Select(f => f.FileName).ToArray());
        Assert.All(first.Files, f => Assert.Equal(AutoExportFileOutcome.Written, f.Outcome));
        var results = await File.ReadAllBytesAsync(Path.Combine(folder, "t_results.xml"));
        var starts = await File.ReadAllBytesAsync(Path.Combine(folder, "t_startlist.xml"));
        Checks.IsIofXml(results);
        Checks.IsIofXml(starts);
        Assert.All([results, starts], f => Assert.Contains("<ua:Coach>Коваль О.</ua:Coach>", Encoding.UTF8.GetString(f)));
        Assert.Equal("ResultList", XDocument.Parse(Encoding.UTF8.GetString(results)).Root!.Name.LocalName);
        Assert.Equal("StartList", XDocument.Parse(Encoding.UTF8.GetString(starts)).Root!.Name.LocalName);
        Assert.Equal(2, first.Commands.Count);
        Assert.All(first.Commands, run => Assert.Contains(Path.GetFileName(run.FilePath!), run.Result.Output));

        // Nothing changed: nothing written, the command does not run.
        var second = await service.ExportAsync(run);
        Assert.All(second.Files, f => Assert.Equal(AutoExportFileOutcome.Unchanged, f.Outcome));
        Assert.Empty(second.Commands);

        // A read-out: the results change, the start list does not.
        await c.AddReadoutAsync(1, "702", "31 32", CompetitionBuilder.At(10, 2), CompetitionBuilder.At(10, 30));
        var third = await service.ExportAsync(run);
        Assert.Equal(AutoExportFileOutcome.Written, third.Files.Single(f => f.FileName == "t_results.xml").Outcome);
        Assert.Equal(AutoExportFileOutcome.Unchanged, third.Files.Single(f => f.FileName == "t_startlist.xml").Outcome);
        Assert.Equal(Path.Combine(folder, "t_results.xml"), Assert.Single(third.Commands).FilePath);

        // A command that fails (once per tick, its arguments name no file) is reported, not thrown, and runs again on
        // the next tick although nothing changed; once it succeeds it rests until the next write.
        var (exit, exitArgs) = Exit(2);
        var failing = run with { Settings = new AutoExportSettings { Folder = folder, Prefix = "f_", CommandPath = exit, CommandArguments = exitArgs } };
        var failed = await service.ExportAsync(failing);
        Assert.Equal(2, Assert.Single(failed.Commands).Result.ExitCode);
        Assert.Null(failed.Commands[0].FilePath);
        var retried = await service.ExportAsync(failing);
        Assert.All(retried.Files, f => Assert.Equal(AutoExportFileOutcome.Unchanged, f.Outcome));
        Assert.Equal(2, Assert.Single(retried.Commands).Result.ExitCode);

        var (exitOk, exitOkArgs) = Exit(0);
        var healed = failing with { Settings = new AutoExportSettings { Folder = folder, Prefix = "f_", CommandPath = exitOk, CommandArguments = exitOkArgs } };
        Assert.Equal(0, Assert.Single((await service.ExportAsync(healed)).Commands).Result.ExitCode);
        Assert.Empty((await service.ExportAsync(healed)).Commands);

        Assert.Empty(Directory.GetFiles(folder, "*.tmp"));
    }
}
