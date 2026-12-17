using System.Text;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Enums;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.BusinessLogic.Services;
using OrientPyx.BusinessLogic.Services.Text;
using OrientPyx.DataAccess.Persistence;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// «Стать» and «№ команди» (docs/team-standings-plan.md, stages 1–2): what a group name says, how a value becomes a sex,
/// the system fields over the participant columns (every write path keeps them), the blank sex filled from the group,
/// the migration of the former «gender» / «Стать» additional fields, and the UOF file of a team championship — the
/// region's team number read apart from the region.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class SexAndTeamNumberTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    [Theory]
    [InlineData("OPEN", null, null, null, "")]
    [InlineData("Діти 10", null, null, null, "")]
    [InlineData("Дорослі", null, null, null, "")]
    [InlineData("МІКС12", GroupSex.Mixed, 12, null, "")]
    [InlineData("МІКС 105", GroupSex.Mixed, null, 105, "")]
    [InlineData("MIX140", GroupSex.Mixed, null, 140, "")]
    [InlineData("M21E", GroupSex.Male, 21, null, "E")]
    [InlineData("м21е", GroupSex.Male, 21, null, "E")]
    [InlineData("Ж21А", GroupSex.Female, 21, null, "A")]
    [InlineData("Ж135", GroupSex.Female, null, 135, "")]
    [InlineData("Ч20", GroupSex.Male, 20, null, "")]
    [InlineData("W35", GroupSex.Female, 35, null, "")]
    public void GroupName_ReadsTheSexTheAgeAndTheAgeSum(string name, GroupSex? sex, int? age, int? ageSum, string suffix)
    {
        var parsed = GroupName.Parse(name);
        Assert.Equal(sex, parsed.Sex);
        Assert.Equal(age, parsed.Age);
        Assert.Equal(ageSum, parsed.AgeSum);
        Assert.Equal(suffix, parsed.Suffix);
    }

    [Fact]
    public void AgeWindow_NoneForASumOfAgesOrAMixedGroup()
    {
        Assert.Equal((null, null), Group.DeriveAgeWindow("Ж135", 2026));
        Assert.Equal((null, null), Group.DeriveAgeWindow("МІКС12", 2026));
        Assert.Equal((null, null), Group.DeriveAgeWindow("Ч21", 2026));
        Assert.NotEqual((null, null), Group.DeriveAgeWindow("Ж14", 2026));
        Assert.NotEqual((null, null), Group.DeriveAgeWindow("Ч55", 2026));
    }

    [Theory]
    [InlineData("Ч", Sex.Male)]
    [InlineData(" чол. ", Sex.Male)]
    [InlineData("Чоловік", Sex.Male)]
    [InlineData("M", Sex.Male)]
    [InlineData("1", Sex.Male)]
    [InlineData("Ж", Sex.Female)]
    [InlineData("жін.", Sex.Female)]
    [InlineData("ЖІНОЧА", Sex.Female)]
    [InlineData("w", Sex.Female)]
    [InlineData("0", Sex.Female)]
    [InlineData("", null)]
    [InlineData("x", null)]
    [InlineData("Д", null)]
    public void SexRules_ReadAnyCommonSpelling(string raw, Sex? expected) => Assert.Equal(expected, SexRules.Parse(raw));

    [Fact]
    public void SexRules_OnlyAManInAWomensGroupBreaksTheRule()
    {
        Assert.True(SexRules.Violates(Sex.Male, GroupSex.Female));
        Assert.False(SexRules.Violates(Sex.Female, GroupSex.Male));
        Assert.False(SexRules.Violates(Sex.Male, GroupSex.Mixed));
        Assert.False(SexRules.Violates(null, GroupSex.Female));
        Assert.Equal(Sex.Female, SexRules.OfGroup("Ж21А"));
        Assert.Null(SexRules.OfGroup("МІКС12"));
        Assert.Null(SexRules.OfGroup("OPEN"));
    }

    [Fact]
    public void Kchu_RegionsLoseTheTeamSuffix_TeamNumbersAndSexAreRead()
    {
        var data = Kchu();
        Assert.Equal(363, data.Participants.Count);

        // «м.Київ8» with RelayLeg 8 → region «м.Київ», team № 8; no region keeps a number.
        Assert.DoesNotContain(data.Participants, p => p.Region.Length > 0 && char.IsAsciiDigit(p.Region[^1]));
        Assert.Equal(19, data.Participants.Select(p => p.Region).Distinct(StringComparer.Ordinal).Count());
        Assert.Equal(
            new Dictionary<int, int> { [1] = 12, [2] = 12, [8] = 10, [9] = 11 },
            data.Participants.Where(p => p.ScoringTeamNumber is not null)
                .GroupBy(p => p.ScoringTeamNumber!.Value).ToDictionary(g => g.Key, g => g.Count()));

        // The file has relay days («3Е»): RelayLeg is never the leg, not a relay event of its own.
        Assert.DoesNotContain(data.Participants, p => p.RelayOnImportedDays);

        // Pol: 1 = man, 0 = woman; one man in a women's group (three women run in men's groups — allowed).
        Assert.All(data.Participants, p => Assert.NotNull(p.Sex));
        Assert.Equal(209, data.Participants.Count(p => p.Sex == Sex.Male));
        Assert.Single(data.Participants, p => SexRules.Violates(p.Sex, GroupName.Parse(p.Group).Sex));
    }

    [Fact]
    public void Uof_ARegionSuffixEqualToRelayLegIsATeamNumber_NotARelayEvent()
    {
        var data = new UofXmlParser().Parse(Uof(
            Sportsman("Один", "1", "Ч21", "1", region: "Одеська2", relayLeg: 2, pol: "1", prim: "примітка"),
            Sportsman("Два", "2", "Ж21", "1", region: "Сумська-1", relayLeg: 1, pol: "0"),
            Sportsman("Три", "3", "Ж21", "1", region: "Сумська", relayLeg: 3, pol: "0"),
            Sportsman("Чотири", "4", "Ч21", "1", region: "Київ12", relayLeg: 2, pol: "")));
        var byName = data.Participants.ToDictionary(p => p.FullName);
        Assert.Equal(("Одеська", 2), (byName["Один"].Region, byName["Один"].ScoringTeamNumber));
        Assert.Equal(("Сумська", 1), (byName["Два"].Region, byName["Два"].ScoringTeamNumber));
        Assert.Equal(("Сумська", 3), (byName["Три"].Region, byName["Три"].ScoringTeamNumber));
        // «12» is not «2» preceded by a digit: the region stays, the number is still the team's.
        Assert.Equal(("Київ12", 2), (byName["Чотири"].Region, byName["Чотири"].ScoringTeamNumber));
        Assert.Null(byName["Чотири"].Sex);
        Assert.All(data.Participants, p => Assert.False(p.RelayOnImportedDays));
    }

    [Fact]
    public async Task Import_Kchu_WritesSexAndTeamNumbers_RegionsWithoutSuffixes()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("kchu"));
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        var data = Kchu();

        var result = await editor.ImportParticipantsAsync(data, clearFirst: false, ParticipantImportScope.AllDays);
        Assert.Equal(363, result.Added);
        Assert.Empty(result.EmptyTeamRegions ?? []);
        var regions = (await editor.GetRegionsAsync()).Select(r => r.Name).ToList();
        Assert.Equal(19, regions.Count);
        Assert.DoesNotContain(regions, r => char.IsAsciiDigit(r[^1]));

        var roster = await editor.GetParticipantRosterAsync();
        Assert.All(roster, r => Assert.Contains(r.Fields.GetValueOrDefault(CustomField.SexKey), new[] { "Ч", "Ж" }));
        Assert.Equal(45, roster.Count(r => r.Fields.ContainsKey(CustomField.TeamNumberKey)));

        // The same file again: nothing about sex / team numbers changes.
        var preview = await editor.PreviewParticipantImportAsync(data, ParticipantImportScope.AllDays);
        Assert.DoesNotContain(preview.Updated.SelectMany(u => u.Changes),
            ch => ch.Field is "field." + CustomField.SexKey or "field." + CustomField.TeamNumberKey);
    }

    [Fact]
    public async Task Import_ReportsTheEmptyRegionsAnEarlierImportMadeOfATeam()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("teamregions"));
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        await editor.AddRegionAsync("м.Київ8");
        await editor.AddRegionAsync("Сумська 2");       // no «Сумська»: not a team of another region
        await editor.AddRegionAsync("м.Київ1");

        var result = await editor.ImportParticipantsAsync(new UofXmlParser().Parse(Uof(
                Sportsman("Один", "1", "Ч21", "1", region: "м.Київ8", relayLeg: 8, pol: "1"),
                Sportsman("Два", "2", "Ч21", "1", region: "м.Київ1", relayLeg: 0, pol: "1"))),
            clearFirst: false, ParticipantImportScope.AllDays);
        // «м.Київ1» with no team number stays a region of its own (and has somebody in it).
        Assert.Equal(["м.Київ8"], result.EmptyTeamRegions);
    }

    [Fact]
    public async Task SystemFields_AreListedAndProtected()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("sysfields"));
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();

        var fields = await editor.GetCustomFieldsAsync();
        Assert.Equal([CustomField.SexKey, CustomField.TeamNumberKey, CustomField.SportsSocietyKey], fields.Where(f => f.IsSystem).Select(f => f.Key));
        Assert.Null(await editor.AddCustomFieldAsync("стать", CustomFieldKind.Text, []));
        Assert.Null(await editor.AddCustomFieldAsync("№ Команди", CustomFieldKind.Number, []));
        Assert.Null(await editor.AddCustomFieldAsync("фст", CustomFieldKind.Text, []));
        Assert.False(await editor.DeleteCustomFieldAsync(CustomField.SexKey));
        Assert.True(await editor.IsCustomFieldLockedAsync(CustomField.TeamNumberKey));
        Assert.Equal(3, (await editor.GetCustomFieldsAsync()).Count(f => f.IsSystem));
    }

    [Fact]
    public async Task Sex_FilledFromTheGroup_KeptByEveryOtherWrite()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("sexwrites"), dayCount: 2);
        await c.AddGroupAsync("Ж21", "31");
        await c.AddGroupAsync("Ч21", "31");
        await c.AddGroupAsync("OPEN", "31");
        await c.AddGroupAsync("МІКС12", "31");
        await c.AddRunnerAsync("Жінка", "1", "101", "Ж21");
        await c.AddRunnerAsync("Відкрита", "2", "102", "OPEN");
        await c.AddRunnerAsync("Змішана", "3", "103", "МІКС12");
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        var store = Sp.GetRequiredService<IEventStore>();
        async Task<Participant> Person(string name) =>
            (await store.GetParticipantsAsync(c.Folder)).Single(p => p.Id == c.Runners[name].Id);

        // A blank sex is filled when the person joins a men's / women's group; OPEN and МІКС give none.
        Assert.Equal(Sex.Female, (await Person("Жінка")).Sex);
        Assert.Null((await Person("Відкрита")).Sex);
        Assert.Null((await Person("Змішана")).Sex);

        // Typed by hand: any spelling becomes «Ч»; a group change never overwrites a sex already there.
        Assert.Equal("Ч", await editor.SetParticipantFieldAsync(c.Runners["Відкрита"].Id, CustomField.SexKey, "чол."));
        await c.UpdateLinkAsync("Відкрита", 1, l => l.GroupId = c.Groups["Ж21"].Id);
        Assert.Equal(Sex.Male, (await Person("Відкрита")).Sex);

        // The team number: a whole number; garbage leaves the stored one, a blank clears it.
        await editor.SetParticipantFieldAsync(c.Runners["Відкрита"].Id, CustomField.TeamNumberKey, "3");
        await editor.SetParticipantFieldAsync(c.Runners["Відкрита"].Id, CustomField.TeamNumberKey, "abc");
        Assert.Equal(3, (await Person("Відкрита")).ScoringTeamNumber);

        // A row save (the identity columns) leaves both alone.
        var row = (await editor.GetParticipantRosterAsync()).Single(r => r.ParticipantId == c.Runners["Відкрита"].Id);
        Assert.Equal("Ч", row.Fields[CustomField.SexKey]);
        Assert.Equal("3", row.Fields[CustomField.TeamNumberKey]);
        await editor.UpdateParticipantIdentityAsync(row with { FullName = "Відкрита Інша", Fields = new Dictionary<string, string>() });
        var after = await Person("Відкрита");
        Assert.Equal((Sex.Male, 3, "Відкрита Інша"), (after.Sex, after.ScoringTeamNumber, after.FullName));

        // Merging groups moves the runners: a blank sex is filled from the target group.
        await editor.SetParticipantFieldAsync(c.Runners["Змішана"].Id, CustomField.SexKey, "");
        await store.MergeGroupAsync(c.Folder, c.Groups["МІКС12"].Id, c.Groups["Ж21"].Id);
        Assert.Equal(Sex.Female, (await Person("Змішана")).Sex);

        await editor.SetParticipantFieldAsync(c.Runners["Відкрита"].Id, CustomField.TeamNumberKey, "");
        Assert.Null((await Person("Відкрита")).ScoringTeamNumber);
    }

    [Fact]
    public async Task FillSexFromGroups_FillsOnlyTheBlankOnes()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("fillsex"));
        await c.AddGroupAsync("Ч21", "31");
        await c.AddGroupAsync("Ж21", "31");
        await c.AddRunnerAsync("Бланк", "1", "101", "Ч21");
        await c.AddRunnerAsync("Жінка в Ч", "2", "102", "Ч21");
        await c.AddRunnerAsync("Жінка", "3", "103", "Ж21");
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        await editor.SetParticipantFieldAsync(c.Runners["Бланк"].Id, CustomField.SexKey, "");
        await editor.SetParticipantFieldAsync(c.Runners["Жінка в Ч"].Id, CustomField.SexKey, "Ж");

        Assert.Equal(1, await editor.FillParticipantSexFromGroupsAsync());
        var sexes = (await Sp.GetRequiredService<IEventStore>().GetParticipantsAsync(c.Folder)).ToDictionary(p => p.FullName, p => p.Sex);
        Assert.Equal(Sex.Male, sexes["Бланк"]);
        Assert.Equal(Sex.Female, sexes["Жінка в Ч"]);
        Assert.Equal(0, await editor.FillParticipantSexFromGroupsAsync());
    }

    [Fact]
    public async Task Reimport_WithoutPol_KeepsTheSex()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("reimportsex"));
        await c.SelectAsync();
        var editor = Sp.GetRequiredService<ICompetitionEditorService>();
        await editor.ImportParticipantsAsync(new UofXmlParser().Parse(Uof(
            Sportsman("Один", "77", "OPEN", "1", region: "Одеська2", relayLeg: 2, pol: "0"))), clearFirst: false, ParticipantImportScope.AllDays);
        await editor.ImportParticipantsAsync(new UofXmlParser().Parse(Uof(
            Sportsman("Один", "77", "OPEN", "1", region: "Одеська", relayLeg: 0, pol: ""))), clearFirst: false, ParticipantImportScope.AllDays);
        var p = (await Sp.GetRequiredService<IEventStore>().GetParticipantsAsync(c.Folder)).Single();
        Assert.Equal((Sex.Female, 2), (p.Sex, p.ScoringTeamNumber));
    }

    [Fact]
    public async Task Migration_MovesTheGenderAndStatFieldsIntoTheColumn()
    {
        var folder = Path.Combine(Path.GetTempPath(), "orientpyx-tests", "migrate-sex-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var options = new DbContextOptionsBuilder<EventDbContext>()
            .UseSqlite($"Data Source={Path.Combine(folder, "event.db")};Pooling=False")
            .Options;
        static string Text(Guid id) => id.ToString("D").ToUpperInvariant();
        var (plugin, both, garbage, userOnly, none) = (Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        await using (var db = new EventDbContext(options))
        {
            await db.GetService<IMigrator>().MigrateAsync("20261215070723_PluginNames");
            foreach (var (id, name) in new[] { (plugin, "Плагін"), (both, "Обидва"), (garbage, "Сміття"), (userOnly, "Свій"), (none, "Без") })
                await db.Database.ExecuteSqlRawAsync(
                    """
                    INSERT INTO "Participants" ("Id", "CheckedIn", "Coach", "CreatedAt", "FsouCode", "FullName", "IsFsouMember",
                        "Note", "Number", "Payment", "PaysRaisedFee", "Rank", "Representative", "Team")
                    VALUES ({0}, 0, '', '2026-12-01 00:00:00+00:00', '', {1}, 0, '', '', '', 0, '', '', '');
                    """, Text(id), name);
            await db.Database.ExecuteSqlRawAsync(
                """
                INSERT INTO "CustomFields" ("Key", "Kind", "Label", "OptionsJson", "Order", "Source")
                VALUES ('gender', 'Choice', 'Стать', '[]', 0, 'plugin:weighted-relay'),
                       ('stat', 'Text', ' СТАТЬ ', '[]', 1, 'user'),
                       ('club_note', 'Text', 'Нотатка', '[]', 2, 'user');
                """);
            foreach (var (id, key, value) in new[]
                     {
                         (plugin, "gender", "M"), (both, "gender", "Жін."), (both, "stat", "Ч"),
                         (garbage, "gender", "x"), (garbage, "stat", "чоловік"), (userOnly, "stat", " ЖІНКА "),
                         (none, "club_note", "ч"),
                     })
                await db.Database.ExecuteSqlRawAsync(
                    """INSERT INTO "ParticipantFieldValues" ("ParticipantId", "Key", "Value") VALUES ({0}, {1}, {2});""",
                    Text(id), key, value);
        }

        await using (var db = new EventDbContext(options))
        {
            await db.Database.MigrateAsync();
            var sexes = await db.Participants.ToDictionaryAsync(p => p.Id, p => p.Sex);
            Assert.Equal(Sex.Male, sexes[plugin]);
            Assert.Equal(Sex.Female, sexes[both]);        // the plugins' field first
            Assert.Equal(Sex.Male, sexes[garbage]);       // an unrecognised value falls through to «Стать»
            Assert.Equal(Sex.Female, sexes[userOnly]);
            Assert.Null(sexes[none]);
            Assert.Equal(["club_note"], await db.CustomFields.Select(f => f.Key).ToListAsync());
            Assert.Equal(["club_note"], await db.ParticipantFieldValues.Select(v => v.Key).ToListAsync());
            Assert.All(await db.Participants.ToListAsync(), p => Assert.Null(p.ScoringTeamNumber));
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

    private static string Uof(params string[] sportsmen) => "<UOFData>" + string.Concat(sportsmen) + "</UOFData>";

    private static string Sportsman(string name, string code, string group, string days,
        string region = "", int relayLeg = 0, string pol = "", string prim = "") => $"""
        <Sportsman><FIO>{name}</FIO><FOUCode>{code}</FOUCode><FSOU>1</FSOU><Birthday>01.01.1990</Birthday>
          <Group>{group}</Group><Region>{region}</Region><RelayLeg>{relayLeg}</RelayLeg><ProgEvent>{days}</ProgEvent>
          {(pol.Length > 0 ? $"<Pol>{pol}</Pol>" : "")}{(prim.Length > 0 ? $"<Prim>{prim}</Prim>" : "")}<PsRel>0</PsRel></Sportsman>
        """;
}
