using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.BusinessLogic.Services.Text;
using OrientPyx.DataAccess.Persistence;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// «ФСТ» — the system field over <see cref="Participant.SportsSociety"/>: the UOF file's <c>&lt;FST&gt;</c> code read and
/// imported (a re-import without it keeps it), a mapped CSV column, the hand edit, and the migration of a former
/// additional field «ФСТ».
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SportsSocietyTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    // The codes of the КЧУ 2026 file (91 of 363 records carry one).
    private static readonly Dictionary<string, int> KchuSocieties = new()
    {
        ["О"] = 28, ["С"] = 25, ["У"] = 15, ["К"] = 11, ["Д"] = 8, ["І"] = 4,
    };

    [Fact]
    public void Uof_ReadsTheFstCode()
    {
        var data = Kchu();
        Assert.Equal(KchuSocieties,
            data.Participants.Where(p => p.SportsSociety.Length > 0)
                .GroupBy(p => p.SportsSociety).ToDictionary(g => g.Key, g => g.Count()));

        var one = new UofXmlParser().Parse(
            "<UOFData><Sportsman><FIO>Один</FIO><FOUCode>1</FOUCode><FST> ЗСУ </FST></Sportsman>" +
            "<Sportsman><FIO>Два</FIO><FOUCode>2</FOUCode></Sportsman></UOFData>");
        Assert.Equal(["ЗСУ", ""], one.Participants.Select(p => p.SportsSociety));
    }

    [Fact]
    public async Task Import_Kchu_WritesIt_TheSameFileChangesNothing_AFileWithoutItKeepsIt()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("kchufst"));
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        var data = Kchu();
        await editor.ImportParticipantsAsync(data, clearFirst: false, ParticipantImportScope.AllDays);

        async Task<Dictionary<string, int>> Societies() =>
            (await editor.GetParticipantRosterAsync())
                .Where(r => r.Fields.ContainsKey(CustomField.SportsSocietyKey))
                .GroupBy(r => r.Fields[CustomField.SportsSocietyKey]).ToDictionary(g => g.Key, g => g.Count());
        Assert.Equal(KchuSocieties, await Societies());

        var preview = await editor.PreviewParticipantImportAsync(data, ParticipantImportScope.AllDays);
        Assert.DoesNotContain(preview.Updated.SelectMany(u => u.Changes),
            ch => ch.Field == CustomField.ColumnPrefix + CustomField.SportsSocietyKey);

        // A blank in the file never clears the stored code.
        var without = data with { Participants = data.Participants.Select(p => p with { SportsSociety = "" }).ToList() };
        await editor.ImportParticipantsAsync(without, clearFirst: false, ParticipantImportScope.AllDays);
        Assert.Equal(KchuSocieties, await Societies());
    }

    [Fact]
    public async Task Import_AMappedColumnFillsIt_TheFieldGoesByItsFileNames()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("csvfst"));
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();

        var field = Assert.Single(await editor.GetImportFieldsAsync(), f => f.Key == CustomField.SportsSocietyKey);
        Assert.True(field.Field.IsSystem);
        Assert.All(new[] { "ФСТ", "фст", "FST", "ФСТ/відомство", "Відомство" }, name => Assert.True(field.Matches(name), name));

        await editor.ImportParticipantsAsync(new UofParticipantData
        {
            Participants =
            [
                new UofParticipant
                {
                    FullName = "Із таблиці", FsouCode = "77", DayNumbers = [1],
                    Fields = new Dictionary<string, string> { [CustomField.SportsSocietyKey] = " Д " }
                }
            ]
        }, clearFirst: false, ParticipantImportScope.AllDays);
        var person = Assert.Single(await Sp.GetRequiredService<IEventStore>().GetParticipantsAsync(c.Folder));
        Assert.Equal("Д", person.SportsSociety);
    }

    [Fact]
    public async Task HandEdit_WritesItAsTyped_ARowSaveKeepsIt_ABlankClearsIt()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("fstwrites"));
        await c.AddGroupAsync("Ч21", "31");
        await c.AddRunnerAsync("Бігун", "1", "101", "Ч21");
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        var store = Sp.GetRequiredService<IEventStore>();
        var id = c.Runners["Бігун"].Id;
        async Task<string> Stored() => (await store.GetParticipantsAsync(c.Folder)).Single(p => p.Id == id).SportsSociety;

        Assert.Equal("ЗСУ", await editor.SetParticipantFieldAsync(id, CustomField.SportsSocietyKey, " ЗСУ "));
        Assert.Equal("ЗСУ", await Stored());

        var row = (await editor.GetParticipantRosterAsync()).Single(r => r.ParticipantId == id);
        Assert.Equal("ЗСУ", row.Fields[CustomField.SportsSocietyKey]);
        await editor.UpdateParticipantIdentityAsync(row with { FullName = "Бігун Інший", Fields = new Dictionary<string, string>() });
        Assert.Equal("ЗСУ", await Stored());

        await editor.SetParticipantFieldAsync(id, CustomField.SportsSocietyKey, "");
        Assert.Equal("", await Stored());
        Assert.DoesNotContain(await store.GetParticipantFieldValuesAsync(c.Folder), v => v.Key == CustomField.SportsSocietyKey);
    }

    [Fact]
    public async Task Migration_MovesAnFstFieldIntoTheColumn()
    {
        var folder = Path.Combine(Path.GetTempPath(), "orientpyx-tests", "migrate-fst-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var options = new DbContextOptionsBuilder<EventDbContext>()
            .UseSqlite($"Data Source={Path.Combine(folder, "event.db")};Pooling=False")
            .Options;
        static string Text(Guid id) => id.ToString("D").ToUpperInvariant();
        var (keyed, labelled, both, blankFirst, none) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using (var db = new EventDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync("20261216233852_GroupMinAgeSum");
            foreach (var (id, name) in new[] { (keyed, "Ключ"), (labelled, "Назва"), (both, "Обидва"), (blankFirst, "Порожнє"), (none, "Без") })
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO "Participants" ("Id", "CheckedIn", "Coach", "CreatedAt", "FsouCode", "FullName", "IsFsouMember",
                        "Note", "Number", "Payment", "PaysRaisedFee", "Rank", "Representative", "Team")
                    VALUES ({0}, 0, '', '2026-12-01 00:00:00+00:00', '', {1}, 0, '', '', '', 0, '', '', '');
                    """, Text(id), name);
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO "CustomFields" ("Key", "Kind", "Label", "OptionsJson", "Order", "Source")
                VALUES ('fst', 'Text', 'ФСТ', '', 0, 'user'),
                       ('vidomstvo', 'Text', ' FST ', '', 1, 'user'),
                       ('club_note', 'Text', 'Нотатка', '', 2, 'user');
                """);
            foreach (var (id, key, value) in new[]
                     {
                         (keyed, "fst", " Д "), (labelled, "vidomstvo", "ЗСУ"), (both, "fst", "О"), (both, "vidomstvo", "С"),
                         (blankFirst, "fst", "  "), (blankFirst, "vidomstvo", "К"), (none, "club_note", "У"),
                     })
                await db.Database.ExecuteSqlRawAsync(
                    """INSERT INTO "ParticipantFieldValues" ("ParticipantId", "Key", "Value") VALUES ({0}, {1}, {2});""",
                    Text(id), key, value);
        }

        await using (var db = new EventDbContext(options))
        {
            await db.Database.MigrateAsync();
            var societies = await db.Participants.ToDictionaryAsync(p => p.Id, p => p.SportsSociety);
            Assert.Equal("Д", societies[keyed]);
            Assert.Equal("ЗСУ", societies[labelled]);
            Assert.Equal("О", societies[both]);           // the field keyed «fst» first
            Assert.Equal("К", societies[blankFirst]);     // a blank value falls through to the other field
            Assert.Equal("", societies[none]);
            Assert.Equal(["club_note"], await db.CustomFields.Select(f => f.Key).ToListAsync());
            Assert.Equal(["club_note"], await db.ParticipantFieldValues.Select(v => v.Key).ToListAsync());
        }
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(folder, recursive: true); } catch (IOException) { }
    }

    private static UofParticipantData Kchu()
    {
        XmlEncodingReader.EnsureCodePagesRegistered();
        var bytes = System.IO.File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Uof", "kchu-2026.uof.xml"));
        return new UofXmlParser().Parse(XmlEncodingReader.DecodeXml(bytes));
    }
}
