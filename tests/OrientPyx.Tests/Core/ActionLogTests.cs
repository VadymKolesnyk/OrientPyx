using Microsoft.Extensions.DependencyInjection;
using OrientPyx.BusinessLogic.Entities;
using OrientPyx.BusinessLogic.Interfaces;
using OrientPyx.BusinessLogic.Models;
using OrientPyx.Tests.Support;

namespace OrientPyx.Tests.Core;

/// <summary>
/// «Довідка → Журнал дій»: every committed write to event.db is appended to the competition's action-log.jsonl (with or
/// without an undo step), and the editor reads it back newest first with ids resolved to names.
/// </summary>
[Collection(AppCollection.Name)]
public sealed class ActionLogTests
{
    private static IServiceProvider Sp => TestEnvironment.Instance.Services;

    private static IEventStore Store => Sp.GetRequiredService<IEventStore>();

    private static ICompetitionEditorService Editor => Sp.GetRequiredService<ICompetitionEditorService>();

    [Fact]
    public async Task AddEditDelete_AreLoggedWithNamesAndOldValues()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("actlog"));
        await c.AddGroupAsync("Ч21", "31 32");
        var runner = await c.AddRunnerAsync("Бігун", "7", "1001", "Ч21", new TimeSpan(10, 0, 0));

        await c.UpdateLinkAsync("Бігун", 1, l => l.Chip = "2002");
        runner.FullName = "Бігун Новий";
        await Store.UpdateParticipantAsync(c.Folder, runner);
        await Store.DeleteParticipantAsync(c.Folder, runner.Id);

        await c.SelectAsync();
        var log = await Editor.GetActionLogAsync(1000);

        // Newest first: the deletion keeps the old name.
        var deleted = log.First(i => i.Entity == nameof(Participant) && i.Kind == ActionLogChangeKind.Deleted);
        Assert.Equal("7 Бігун Новий", deleted.Subject);

        var renamed = log.Single(i => i.Entity == nameof(Participant) && i.Kind == ActionLogChangeKind.Modified
                                      && i.Fields.Any(f => f.Name == nameof(Participant.FullName)));
        var field = renamed.Fields.Single(f => f.Name == nameof(Participant.FullName));
        Assert.Equal(("Бігун", "Бігун Новий"), (field.Before, field.After));

        // A day row is named after its participant (by id, under the name the log saw last), its day known.
        var chip = log.Single(i => i.Entity == nameof(ParticipantDay) && i.Kind == ActionLogChangeKind.Modified
                                   && i.Fields.Any(f => f.Name == nameof(ParticipantDay.Chip)));
        Assert.Equal("7 Бігун Новий", chip.Subject);
        Assert.Equal(1, chip.DayNumber);
        Assert.Contains(chip.Fields, f => f is { Name: nameof(ParticipantDay.Chip), Before: "1001", After: "2002" });

        Assert.Contains(log, i => i.Entity == nameof(Group) && i.Kind == ActionLogChangeKind.Added && i.Subject == "Ч21");
        // No internal id reaches the screen: not as a value, not as a subject.
        Assert.DoesNotContain(log, i => Guid.TryParse(i.Subject, out _)
                                        || i.Fields.Any(f => Guid.TryParse(f.Before, out _) || Guid.TryParse(f.After, out _)));
        Assert.DoesNotContain(log.SelectMany(i => i.Fields), f => f.Name is "Id" or "EventDayId");
        Assert.True(log.Zip(log.Skip(1)).All(p => p.First.Sequence > p.Second.Sequence));
    }

    [Fact]
    public async Task SettingsJson_ShownAsTheValuesThatChanged()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("actlog-json"));
        var men = await c.AddGroupAsync("Ч21", "31 32");
        var women = await c.AddGroupAsync("Ж21", "31 32");
        var day = c.Day(1);
        var standing = new TeamStanding
        {
            Name = "КЧУ дорослі",
            GroupIds = [men.Id, women.Id],
            Days = [new TeamStandingDay { DayId = day.Id, DayNumber = 1, Counted = true }],
        };
        var settings = new TeamStandingsSettings { Standings = [standing], SelectedId = standing.Id };
        await Store.SaveTeamStandingsJsonAsync(c.Folder, System.Text.Json.JsonSerializer.Serialize(settings));

        standing.GroupIds = [men.Id];
        standing.Days[0].Counted = false;
        standing.TeamBy = TeamBy.Club;
        await Store.SaveTeamStandingsJsonAsync(c.Folder, System.Text.Json.JsonSerializer.Serialize(settings));

        await c.SelectAsync();
        var log = await Editor.GetActionLogAsync(1000);
        var edited = log.Single(i => i.Entity == nameof(TeamStandingsSettingsRow) && i.Kind == ActionLogChangeKind.Modified);

        // The standing every change sits under is the row's object; one field per changed value below it, the groups as a set.
        Assert.Equal("КЧУ дорослі", edited.Subject);
        static string Describe(ActionLogField f) =>
            $"{string.Join(" / ", f.Path.Select(p => $"{p.Kind}:{p.Value}"))} | {f.Shape} | {f.Before ?? "—"} | {f.After ?? "—"}";
        var lines = edited.Fields.Select(Describe).ToList();
        Assert.Contains("Property:GroupIds | Set | Ж21 | —", lines);
        Assert.Contains("Day:1 / Property:Counted | Value | true | false", lines);
        Assert.Contains("Property:TeamBy | Value | 0 | 1", lines);
        Assert.Equal(3, lines.Count);

        // The first save (an added row) names the standing; no raw JSON anywhere.
        var added = log.Single(i => i.Entity == nameof(TeamStandingsSettingsRow) && i.Kind == ActionLogChangeKind.Added);
        Assert.Contains(added.Fields, f => f is { Shape: ActionLogFieldShape.Set, After: "КЧУ дорослі" });
        Assert.DoesNotContain(log.SelectMany(i => i.Fields), f => f.Before?.Contains('{') == true || f.After?.Contains('{') == true);
    }

    [Fact]
    public async Task References_AreNamed_AndBulkWritesSayWhatTheyDid()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("actlog-names"));
        await c.AddGroupAsync("Ч21", "31 32");
        var runner = await c.AddRunnerAsync("Бігун", "7", "1001", "Ч21", new TimeSpan(10, 0, 0));
        await c.AddReadoutAsync(1, "1001", "31 32", new TimeSpan(10, 0, 0), new TimeSpan(10, 30, 0));
        await c.SelectAsync();

        // A points rule lives in app.db: the log names it all the same.
        var rule = (await Editor.GetPointsRuleChoicesAsync()).First().Rule;
        await c.UpdateGroupSettingsAsync("Ч21", 1, s => s.PointsRuleId = rule.Id);
        // An additional field's value is known by the field's name; its key and source stay out.
        await Store.AddCustomFieldDefAsync(c.Folder, new CustomFieldDef { Key = "shirt", Label = "Футболка", Kind = "Text" });
        await Store.SetParticipantFieldValueAsync(c.Folder, runner.Id, "shirt", "L");
        await Store.DeleteFinishReadoutsForDayAsync(c.Folder, c.Day(1).Id);

        var log = await Editor.GetActionLogAsync(1000);
        var settings = log.First(i => i.Entity == nameof(GroupDaySettings) && i.Kind == ActionLogChangeKind.Modified);
        Assert.Contains(settings.Fields, f => f is { Name: nameof(GroupDaySettings.PointsRuleId) } && f.After == rule.Name);
        var value = log.Single(i => i.Entity == nameof(ParticipantFieldValue));
        Assert.Equal("7 Бігун · Футболка", value.Subject);
        Assert.DoesNotContain(value.Fields, f => f.Name == nameof(ParticipantFieldValue.Key));
        var field = log.Single(i => i.Entity == nameof(CustomFieldDef));
        Assert.DoesNotContain(field.Fields, f => f.Name is nameof(CustomFieldDef.Key) or nameof(CustomFieldDef.Source));
        var bulk = log.First(i => i.Kind == ActionLogChangeKind.Bulk);
        Assert.Equal((nameof(FinishReadout), "DELETE"), (bulk.Entity, bulk.BulkVerb));
    }

    [Fact]
    public async Task FinishReadout_PunchTimesShownOnlyAsMovedPunches()
    {
        var c = await CompetitionBuilder.CreateAsync(Sp, TestIds.Next("actlog-ro"));
        await c.AddGroupAsync("Ч21", "31 32");
        var readout = await c.AddReadoutAsync(1, "1001", "31 32", new TimeSpan(10, 0, 0), new TimeSpan(10, 30, 0));

        // Move the second punch by 10 s, as the finish-read edit modal would.
        var tokens = readout.PunchTimes.Split(',');
        var oldTicks = long.Parse(tokens[1].Split('@')[1], System.Globalization.CultureInfo.InvariantCulture);
        var newTicks = oldTicks + TimeSpan.FromSeconds(10).Ticks;
        readout.PunchTimes = $"{tokens[0]},32@{newTicks}";
        await Store.UpdateFinishReadoutAsync(c.Folder, readout);

        await c.SelectAsync();
        var log = await Editor.GetActionLogAsync(1000);

        // An added read-out lists its codes («Відмітки»), never the raw «code@ticks» times.
        var added = log.Single(i => i.Entity == nameof(FinishReadout) && i.Kind == ActionLogChangeKind.Added);
        Assert.Contains(added.Fields, f => f.Name == nameof(FinishReadout.Punches));
        Assert.DoesNotContain(added.Fields, f => f.Name == nameof(FinishReadout.PunchTimes));

        // An edit shows only the punch that moved, as «КП час».
        static string At(long ticks) => new DateTimeOffset(ticks, TimeSpan.Zero).ToLocalTime()
            .ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
        var edited = log.Single(i => i.Entity == nameof(FinishReadout) && i.Kind == ActionLogChangeKind.Modified);
        var moved = edited.Fields.Single(f => f.Name == nameof(FinishReadout.PunchTimes));
        Assert.Equal(($"32 {At(oldTicks)}", $"32 {At(newTicks)}"), (moved.Before, moved.After));
    }
}
