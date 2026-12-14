using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.Tests.Support;
using Xunit;
using Xunit.Abstractions;

namespace OrientPyx.Tests.Core;

/// <summary>Export every prepared competition to <c>.opyx</c>, import it under a new identifier, and check the
/// imported copy computes the same results.</summary>
[Collection(AppCollection.Name)]
public sealed class ArchiveRoundTripTests
{
    private readonly ITestOutputHelper _output;

    public ArchiveRoundTripTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public async Task ExportThenImportKeepsResults()
    {
        var env = TestEnvironment.Instance;
        var sp = env.Services;
        var archive = sp.GetRequiredService<IEventArchiveService>();
        var store = sp.GetRequiredService<IEventStore>();
        var session = sp.GetRequiredService<ISessionService>();
        var editor = sp.GetRequiredService<ICompetitionEditorService>();

        foreach (var id in env.EventIds)
        {
            var ev = await env.GetEventAsync(id);
            var days = (await store.GetDaysAsync(ev.FolderPath)).OrderBy(d => d.Number).ToList();
            await session.SelectAsync(ev, days[0]);
            var before = await ResultsSnapshot.BuildAsync(editor, session, days);

            var path = Path.Combine(TestEnvironment.ResultsDir, $"{id}.opyx");
            await store.ReleaseAsync(ev.FolderPath);
            await archive.ExportAsync(id, path);
            var preview = await archive.PreviewImportAsync(path);
            Assert.Equal(id, preview.Identifier);
            Assert.True(preview.IdentifierExists);

            var copyId = $"{id}_rt";
            var imported = await archive.ImportAsync(path, copyId, overwrite: true);
            Assert.Equal(copyId, imported.Competition.Identifier);

            var copyDays = (await store.GetDaysAsync(imported.Competition.FolderPath)).OrderBy(d => d.Number).ToList();
            await session.SelectAsync(imported.Competition, copyDays[0]);
            var after = await ResultsSnapshot.BuildAsync(editor, session, copyDays);
            Assert.Equal(before, after);

            _output.WriteLine($"{id}: {new FileInfo(path).Length / 1024} KB, {preview.MissingPlugins.Count} missing plugins, results identical after import");
        }
    }

    // Saving the archive into the competition's own folder used to pack the file being written: opening it failed
    // midway and left a zip with no event.db. A broken .opyx left there from that must not be packed either.
    [Fact]
    public async Task ExportIntoOwnFolderSkipsArchives()
    {
        var env = TestEnvironment.Instance;
        var archive = env.Services.GetRequiredService<IEventArchiveService>();
        var store = env.Services.GetRequiredService<IEventStore>();
        var id = env.EventIds[0];
        var ev = await env.GetEventAsync(id);

        var leftover = Path.Combine(ev.FolderPath, "old.opyx");
        var path = Path.Combine(ev.FolderPath, $"Архів - {id}.opyx");
        await File.WriteAllBytesAsync(leftover, [1, 2, 3]);
        try
        {
            await store.ReleaseAsync(ev.FolderPath);
            await archive.ExportAsync(id, path);

            using (var zip = System.IO.Compression.ZipFile.OpenRead(path))
            {
                var names = zip.Entries.Select(e => e.FullName).ToList();
                Assert.Contains($"{id}/event.db", names);
                Assert.DoesNotContain(names, n => n.EndsWith(".opyx", StringComparison.OrdinalIgnoreCase)
                                                  || n.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase));
            }
            Assert.Equal(id, (await archive.PreviewImportAsync(path)).Identifier);
            Assert.Empty(Directory.EnumerateFiles(ev.FolderPath, ".opyx-export-*"));
        }
        finally
        {
            File.Delete(leftover);
            File.Delete(path);
        }
    }
}
